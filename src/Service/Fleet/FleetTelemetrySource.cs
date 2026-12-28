using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Warnings;
using RTXLens.Core.Configuration;
using RTXLens.Core.Utilities;
using RTXLens.Service.Configuration;
using RTXLens.Service.Diagnostics;
using RTXLens.Service.Mobile;
using RTXLens.Service.Services;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetTelemetrySource(
    ILogger<FleetTelemetrySource> logger,
    IWarningHardware hardware,
    TimeProvider clock,
    MobileHistoryEndpoints? history = null,
    ServiceLogJournal? journal = null,
    IRuntimeConfiguration? configuration = null,
    SettingsProfileResolver? resolver = null)
{
    private readonly AsyncSignal _warningChanged = new();
    private readonly HashSet<(string Plugin, string Device)> _reporting = [];
    private readonly HashSet<(string Plugin, string Device)> _previous = [];

    private volatile SensorSnapshot? _latest;
    private volatile DeviceWarningProfile[] _profiles = [];
    private volatile HeldGpuLimit[] _limits = [];
    private long _shutdownTicks;
    private DateTimeOffset _nextDiscovery;

    internal event Action? WarningChanged;

    public void Observe(SensorSnapshot snapshot, DeviceWarningProfile[]? profiles = null, HeldGpuLimit[]? limits = null,
        DateTimeOffset? shutdownAt = null)
    {
        var previous = _latest?.Warnings;

        _profiles = profiles ?? [];
        _limits = limits ?? [];

        Interlocked.Exchange(ref _shutdownTicks, shutdownAt?.UtcTicks ?? 0);

        _latest = snapshot;

        if (snapshot.Warnings is { } current
            && (previous?.Sequence != current.Sequence
                || previous.States.Length != current.States.Length
                || !previous.States.Select(w => (w.EpisodeId, w.Phase)).SequenceEqual(current.States.Select(w => (w.EpisodeId, w.Phase)))))
        {
            _warningChanged.Set();
            WarningChanged?.Invoke();
        }
    }

    public Task WaitForUpdateAsync(CancellationToken token) => _warningChanged.WaitAsync(1000, token);

    public ReportSession OpenReports(FleetPermissions permissions, ApprovedSafeguard[]? approved = null)
    {
        if (permissions.HasFlag(FleetPermissions.Monitor))
        {
            _nextDiscovery = default;
        }

        return new ReportSession(this, history, journal, permissions, approved ?? []);
    }

    internal readonly record struct StationInputs(
        AssociationOverview? Overview,
        string? AutomaticMsi,
        bool AutomaticWireView,
        DeviceWarningProfile[] Profiles,
        HeldGpuLimit[] Limits,
        long ShutdownTicks,
        long Revision,
        bool? Notifications,
        ServiceConfiguration? Settings,
        SettingsProfile? Automatic = null,
        IReadOnlyDictionary<string, ConnectorWarningLimits>? AstralDefaults = null);

    internal SensorSnapshot? PolicyReadings => _latest;

    internal StationInputs Inputs()
    {
        var snapshot = _latest;
        var overview = hardware.Latest;
        var automatic = overview?.AutomaticSources(snapshot, clock.GetUtcNow());

        return new(overview, automatic?.FirstOrDefault(s => s.PluginId == "msi-psu")?.ConnectorId,
            automatic?.Any(s => s.PluginId == "wireview-pro2") == true, _profiles, _limits, Interlocked.Read(ref _shutdownTicks),
            snapshot?.ConfigurationRevision ?? 0, snapshot?.Warnings?.NotificationsEnabled, configuration?.Current.Configuration,
            resolver?.Automatic, resolver?.AstralDefaultsByDevice);
    }

    private static FleetStationState Station(StationInputs inputs, ApprovedSafeguard[] approved)
    {
        var inventory = inputs.Overview?.Inventory;

        return new FleetStationState(
            [.. (inventory?.Devices ?? []).Select(d => new FleetDevice(d.PluginId, d.HardwareId ?? d.DeviceId, d.Name, d.Connectors))],
            inventory?.UnavailablePlugins ?? [], inputs.Revision, inputs.Notifications == true,
            [.. inputs.Profiles.Select(p => new FleetProtection(p.Id, p.Enabled, p.ShutdownAfterSeconds, p.PowerReduction?.TargetMilliwatts))],
            inputs.Limits, inputs.ShutdownTicks == 0 ? null : new DateTimeOffset(inputs.ShutdownTicks, TimeSpan.Zero))
        {
            PolicyTargets = PolicyTargets(inputs, approved),
            AppliedPolicy = inputs.Settings?.InstalledPolicy is { } installed && installed.Link != Guid.Empty ? installed.Report() : null,
            WarningStateUnavailable = inputs.Notifications is null,
            StreamIntervalMs = inputs.Settings?.Monitoring.StreamIntervalMs,
            Plugins = inputs.Settings is { } settings
                ? [.. settings.Plugins.Select(p => new FleetPlugin(p.Key, p.Value.Enabled, p.Value.PollIntervalMs, p.Value.StaleAfterMs))]
                : []
        };
    }

    internal sealed class ReportSession : IDisposable
    {
        private readonly FleetTelemetrySource _source;
        private readonly MobileHistoryEndpoints? _history;
        private readonly ServiceLogJournal? _journal;
        private readonly ApprovedSafeguard[] _approved;
        private readonly bool _monitor;

        private long _sequence;
        private long _changes = -1;
        private (DateTimeOffset Time, Guid Id) _cursor;
        private StationInputs? _inputs;
        private FleetStationState? _station;
        private DateTimeOffset _pulse;

        public bool More { get; private set; }

        public ReportSession(FleetTelemetrySource source, MobileHistoryEndpoints? history, ServiceLogJournal? journal, FleetPermissions permissions, ApprovedSafeguard[] approved)
        {
            _approved = approved;
            _source = source;
            _monitor = permissions.HasFlag(FleetPermissions.Monitor);
            _history = permissions.HasFlag(FleetPermissions.History) ? history : null;

            _journal = _monitor ? journal : null;

            if (_journal is not null)
            {
                _journal.ReactionPublished += source._warningChanged.Set;
                if (!permissions.HasFlag(FleetPermissions.History))
                {
                    _sequence = _journal.LatestSequence;
                }
            }
        }

        public void Dispose()
        {
            if (_journal is not null)
            {
                _journal.ReactionPublished -= _source._warningChanged.Set;
            }
        }

        public FleetSessionMessage Next(FleetSessionMessage message, FleetSessionMessage reply, WorkstationResult? result, CancellationToken token)
        {
            More = false;

            var now = DateTimeOffset.UtcNow;
            var pulse = now >= _pulse;

            if (pulse)
            {
                _pulse = now.AddSeconds(5);
            }

            var reactions = _journal?.ReactionsAfter(ref _sequence, reply.ReactionsSince, 24) ?? [];
            More = reactions.Length == 24;

            var sample = _source.Read(message.Permissions, reply.IncludeDetails, token, reply.InspectionGpuId);
            FleetStationState? station = null;

            if (_monitor)
            {
                var inputs = _source.Inputs();

                if (inputs != _inputs)
                {
                    _inputs = inputs;
                    var current = Station(inputs, _approved);

                    if (_station is null || !SameState(_station, current))
                    {
                        station = _station = current;
                    }
                }
            }

            token.ThrowIfCancellationRequested();

            return message with
            {
                Kind = SessionMessageKind.Heartbeat,
                Pulse = pulse,
                Telemetry = sample,
                Station = station,
                Reactions = reactions.Length == 0 ? null : [.. reactions.Select(r => new FleetReaction(r.Timestamp, $"{r.Code} · {r.Message}"))],
                History = ReadPage(reply.HistorySince),
                Challenge = Guid.NewGuid(),
                Result = result
            };
        }

        private FleetIncident[]? ReadPage(DateTimeOffset since)
        {
            if (_history is null || _history.WarningChanges == _changes)
            {
                return null;
            }

            var changes = _history.WarningChanges;

            var page = _history.WarningSummaries()
                .Where(i => (i.EndedAt ?? i.StartedAt) >= since && (i.EndedAt ?? i.StartedAt, i.Id).CompareTo(_cursor) > 0)
                .OrderBy(i => i.EndedAt ?? i.StartedAt).ThenBy(i => i.Id)
                .Take(32)
                .Select(i => Incident(_history.WarningDetails(i.Id) ?? i))
                .ToArray();

            if (page.Length < 32)
            {
                _changes = changes;
            }
            else
            {
                More = true;
            }

            if (page.Length == 0)
            {
                return null;
            }

            var last = page[^1];
            _cursor = (last.EndedAt ?? last.StartedAt, last.Id);

            return page;
        }
    }

    private static FleetIncident Incident(WarningIncident item)
    {
        var devices = item.GpuReadings
            .Select(r => r.Identity.DeviceId)
            .Distinct()
            .Take(2)
            .ToArray();

        return new(item.Id, item.Title, item.Source, item.StartedAt, item.EndedAt, item.Status)
        {
            DeviceId = item.DeviceId,
            Connector = item.Connector,
            GpuDeviceId = item.Source is "generic-nvidia" or "asus-astral" ? item.DeviceId : devices.Length == 1 ? devices[0] : null,
            Detail = item.Detail,
            Evidence = Evidence(item.Thresholds, item.Title.Contains("VRAM", StringComparison.OrdinalIgnoreCase))
        };
    }

    private static FleetEvidence? Evidence(WarningThreshold[] thresholds, bool vram)
    {
        var limit = thresholds.FirstOrDefault(t => t.OutsideLimit == true) ?? thresholds.FirstOrDefault();
        if (limit is null)
        {
            return null;
        }

        var mask = limit.Pin is >= 1 and <= 6 ? 1 << (limit.Pin.Value - 1) : 0;
        var measured = limit.Measured;

        foreach (var pin in limit.OffendingPins)
        {
            if (pin.Pin is >= 1 and <= 6)
            {
                mask |= 1 << (pin.Pin - 1);
            }

            if (limit.Unit is SensorUnit.Amperes or SensorUnit.Volts && (!measured.HasValue || (limit.IsMinimum ? pin.Value < measured : pin.Value > measured)))
            {
                measured = pin.Value;
            }
        }

        return new(limit.Unit, limit.Limit, measured, limit.IsMinimum, mask, vram);
    }

    internal static bool SameState(FleetStationState a, FleetStationState b) =>
        a.AppliedPolicy?.Id == b.AppliedPolicy?.Id
        && a.AppliedPolicy?.Applied == b.AppliedPolicy?.Applied
        && a.StreamIntervalMs == b.StreamIntervalMs
        && a.PolicyTargets.Length == b.PolicyTargets.Length
        && a.PolicyTargets.Zip(b.PolicyTargets).All(pair => (pair.First with { Values = pair.Second.Values }) == pair.Second
                                                            && pair.First.Values.SequenceEqual(pair.Second.Values))
        && a.Plugins.SequenceEqual(b.Plugins)
        && a.ConfigurationRevision == b.ConfigurationRevision
        && a.WarningStateUnavailable == b.WarningStateUnavailable
        && a.NotificationsEnabled == b.NotificationsEnabled
        && a.ShutdownAt == b.ShutdownAt
        && a.HeldLimits.SequenceEqual(b.HeldLimits)
        && a.Protection.SequenceEqual(b.Protection)
        && a.UnavailablePlugins.SequenceEqual(b.UnavailablePlugins)
        && a.Devices.Length == b.Devices.Length
        && a.Devices.Zip(b.Devices).All(pair =>
            pair.First.Plugin == pair.Second.Plugin && pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name &&
            pair.First.Connectors.SequenceEqual(pair.Second.Connectors));

    public FleetTelemetry? Read(FleetPermissions permissions, bool details, CancellationToken token, string? gpuId)
    {
        var now = clock.GetUtcNow();
        if ((permissions & (FleetPermissions.Monitor | FleetPermissions.Notifications)) == 0 || _latest is null)
        {
            return null;
        }

        if (permissions.HasFlag(FleetPermissions.Monitor) && InventoryChanged(_latest, now))
        {
            _nextDiscovery = now.AddMinutes(1);

            try
            {
                hardware.Read(token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
                logger.LogWarning(error, "Fleet hardware associations unavailable");
            }
        }

        return Project(_latest, hardware.Latest, permissions, details, clock.GetUtcNow(), gpuId);
    }

    private bool InventoryChanged(SensorSnapshot snapshot, DateTimeOffset now)
    {
        _reporting.Clear();

        foreach (var reading in snapshot.AllSensors())
        {
            var id = reading.Identity;
            if (id.IsGpuStatus() || id.Component is SensorComponent.GpuPin or SensorComponent.PsuPin)
            {
                _reporting.Add((id.PluginId, id.DeviceId));
            }
        }

        if (now < _nextDiscovery && _reporting.SetEquals(_previous))
        {
            return false;
        }

        _previous.Clear();
        _previous.UnionWith(_reporting);

        return true;
    }

    internal static FleetTelemetry? Project(SensorSnapshot snapshot, AssociationOverview? overview, FleetPermissions permissions, bool details, DateTimeOffset now, string? gpuId = null)
    {
        var monitor = permissions.HasFlag(FleetPermissions.Monitor);
        var notify = permissions.HasFlag(FleetPermissions.Notifications);

        if ((!monitor && !notify) || now - snapshot.Timestamp > TimeSpan.FromSeconds(5))
        {
            return null;
        }

        var valid = snapshot.AllSensors()
            .Where(r => r is { Quality: ReadingQuality.Valid, Value: { } value } && double.IsFinite(value) && r.ObservedAt <= now &&
                        now - r.ObservedAt < TimeSpan.FromSeconds(5))
            .ToArray();

        var cards = valid
            .Where(r => r.Identity.PluginId is "generic-nvidia" or "asus-astral" &&
                        (r.Identity.IsGpuStatus() || r.Identity.IsGpuDiagnostic() || r.Identity.Component == SensorComponent.GpuPin))
            .GroupBy(r => r.Identity.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var devices = overview?.Inventory.Devices ?? [];
        var automatic = overview?.AutomaticSources(snapshot, now) ?? [];

        var warnings = (
                from state in snapshot.Warnings?.States ?? []
                where state.Phase == WarningPhase.Active
                let alert = notify && snapshot.Warnings?.NotificationsEnabled == true && state.NotificationSequence > 0
                where monitor || alert
                let source = new FleetSource(state.PluginId, state.DeviceId, state.ConnectorId)
                select new FleetWarning(state.EpisodeId, source, monitor ? Target(source) : null, state.Title, state.Detail, state.StartedAt, alert)
                {
                    Evidence = monitor ? Evidence(state.Thresholds, state.TypeId.EndsWith("/memory-temperature", StringComparison.Ordinal)) : null,
                    LastNotificationAt = monitor ? state.LastNotificationAt : null
                }
            ).ToList();

        if (!monitor)
        {
            return new([], [.. warnings.Take(256)], null);
        }

        var sources = valid
            .Where(r => r.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin
                or SensorComponent.GpuConnector or SensorComponent.PsuConnector or SensorComponent.MonitorBoard or SensorComponent.ExternalProbe)
            .Where(r => r.Identity.PluginId is "wireview-pro2" or "asus-astral" or "msi-psu");

        var gpus = cards
            .Select(Card)
            .DistinctBy(card => card.Id)
            .Take(128)
            .ToArray();

        if (!details)
        {
            var external = sources
                .Select(r => r.Identity)
                .Where(id => id.PluginId != "asus-astral")
                .DistinctBy(id => (id.PluginId, id.DeviceId, id.ConnectorId));

            return new(gpus, [.. warnings.Take(256)], null)
            {
                HasUnassignedMonitors = external.Any(id => Target(new(id.PluginId, id.DeviceId, id.ConnectorId)) is null)
            };
        }

        var monitors = sources
            .GroupBy(r => new FleetSource(r.Identity.PluginId, r.Identity.DeviceId, r.Identity.ConnectorId))
            .Select(group => (Group: group, GpuId: Target(group.Key)))
            .ToArray();

        var selected = gpuId is not null ? cards.FirstOrDefault(group => Id(group.Key) == gpuId) : null;

        return new(gpus, [.. warnings.Take(256)],
            [.. monitors.Where(item => item.GpuId == gpuId).Take(256).Select(item => Pins(item.Group, item.GpuId))])
        {
            HasUnassignedMonitors = monitors.Any(item => item.GpuId is null),
            Inspection = new(gpuId, selected is null
                ? []
                : Sensors(selected
                    .OrderByDescending(r => r.Identity.PluginId == "generic-nvidia")
                    .Where(r => r.Identity.IsGpuStatus() || r.Identity.IsGpuDiagnostic())
                    .DistinctBy(r => (r.Identity.Component, r.Identity.Metric, r.Identity.Channel))))
        };

        static FleetSensor[] Sensors(IEnumerable<SensorReading> readings) =>
            [.. readings.Take(128).Select(r => new FleetSensor(r.Identity.Component, r.Identity.Metric, r.Unit, r.Value!.Value, r.Identity.Channel))];

        HardwareDevice? Gpu(string address) => Device("generic-nvidia", address);

        string Id(string address) => Gpu(address)?.HardwareId ?? address;

        string? Target(FleetSource source)
        {
            if (source.PluginId is "generic-nvidia" or "asus-astral")
            {
                return Id(source.DeviceId);
            }

            var resolved = overview?.Resolve(source.PluginId, source.DeviceId, source.ConnectorId);
            if (resolved is not null)
            {
                return resolved.HardwareId;
            }

            return Device(source.PluginId, source.DeviceId)?.HardwareId is { } id &&
                   automatic.Contains(new(source.PluginId, id, source.ConnectorId))
                ? devices.Single(d => d.PluginId == "generic-nvidia").HardwareId
                : null;
        }

        FleetGpu Card(IGrouping<string, SensorReading> group)
        {
            var inspecting = details && Id(group.Key) == gpuId;
            var ordered = group.OrderByDescending(r => r.Identity.PluginId == "generic-nvidia").ToArray();

            var name = Gpu(group.Key) is { } device && overview is not null
                ? overview.GpuName(device)
                : Device("asus-astral", group.Key)?.Name ?? group.Key;

            return new(Id(group.Key), name, Value(SensorComponent.GpuBoard, SensorMetric.Power),
                Value(SensorComponent.GpuCore, SensorMetric.Temperature),
                Value(SensorComponent.GpuCore, SensorMetric.Utilization),
                inspecting ? Value(SensorComponent.GpuMemory, SensorMetric.MemoryUsed) : null,
                inspecting ? Value(SensorComponent.GpuMemory, SensorMetric.MemoryTotal) : null,
                inspecting ? Value(SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit) : null,
                Value(SensorComponent.GpuMemory, SensorMetric.Temperature)) { DeviceId = group.Key };

            double? Value(SensorComponent component, SensorMetric metric) =>
                ordered.FirstOrDefault(r => r.Identity.Component == component && r.Identity.Metric == metric)?.Value;
        }

        FleetMonitor Pins(IGrouping<FleetSource, SensorReading> group, string? target)
        {
            var source = group.Key;
            var name = Device(source.PluginId, source.DeviceId)?.Name ?? source.DeviceId;

            var currents = Enumerable.Range(1, 6)
                .Select(pin => group.FirstOrDefault(r => r.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin &&
                    r.Identity.Channel == pin && r.Identity.Metric == SensorMetric.Current)?.Value)
                .ToArray();

            var voltage = group.FirstOrDefault(r => r.Identity is { Component: SensorComponent.GpuConnector, Metric: SensorMetric.Voltage })?.Value;
            var limit = snapshot.PinWarningLimits?.FirstOrDefault(item => item.PluginId == source.PluginId &&
                                                                          item.DeviceId == source.DeviceId && item.ConnectorId == source.ConnectorId);
            return new(source, target, name, currents, voltage, limit?.OvercurrentAmperes) { Sensors = Sensors(group) };
        }

        HardwareDevice? Device(string plugin, string address) => devices.FirstOrDefault(d =>
            d.PluginId == plugin && d.DeviceId.Equals(address, StringComparison.OrdinalIgnoreCase));
    }
}
