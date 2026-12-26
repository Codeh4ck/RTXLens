using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Warnings;
using RTXLens.Core.Utilities;
using RTXLens.Service.Mobile;
using RTXLens.Service.Services;

namespace RTXLens.Service.Fleet;

internal sealed class FleetTelemetrySource(ILogger<FleetTelemetrySource> logger, IWarningHardware hardware, TimeProvider clock, MobileHistoryEndpoints? history = null)
{
    private readonly AsyncSignal _warningChanged = new();

    private volatile SensorSnapshot? _latest;
    private DateTimeOffset _nextDiscovery;

    public void Observe(SensorSnapshot snapshot)
    {
        var previous = _latest?.Warnings;
        _latest = snapshot;

        if (snapshot.Warnings is { } current && (previous?.Sequence != current.Sequence
                                                 || previous.States.Length != current.States.Length
                                                 || !previous.States.Select(w => (w.EpisodeId, w.Phase))
                                                     .SequenceEqual(current.States.Select(w => (w.EpisodeId, w.Phase)))))
        {
            _warningChanged.Set();
        }
    }

    public Task WaitForUpdateAsync(CancellationToken token) => _warningChanged.WaitAsync(1000, token);

    public FleetIncident[] ReadHistory() => history is null
        ? []
        :
        [
            .. history.Summaries()
                .Where(item => item.Kind == "warning")
                .OrderByDescending(item => item.StartedAt)
                .Take(100)
                .Select(item => new FleetIncident(item.Id, item.Title, item.Source, item.StartedAt, item.EndedAt, item.Status))
        ];

    public FleetTelemetry? Read(FleetPermissions permissions, bool details, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if ((permissions & (FleetPermissions.Monitor | FleetPermissions.Notifications)) == 0 || _latest is null)
        {
            return null;
        }

        if (permissions.HasFlag(FleetPermissions.Monitor) && now >= _nextDiscovery)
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

        return Project(_latest, hardware.Latest, permissions, details, clock.GetUtcNow());
    }

    internal static FleetTelemetry? Project(SensorSnapshot snapshot, AssociationOverview? overview, FleetPermissions permissions, bool details, DateTimeOffset now)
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
                        (r.Identity.IsGpuStatus() || r.Identity.Component == SensorComponent.GpuPin))
            .GroupBy(r => r.Identity.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var devices = overview?.Inventory.Devices ?? [];
        var automatic = overview?.AutomaticSources(snapshot, now) ?? [];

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
                ? devices.Single(d => d.PluginId == "generic-nvidia").HardwareId : null;
        }

        FleetGpu Card(IGrouping<string, SensorReading> group)
        {
            var ordered = group.OrderByDescending(r => r.Identity.PluginId == "generic-nvidia").ToArray();
            double? Value(SensorComponent component, SensorMetric metric) =>
                ordered.FirstOrDefault(r => r.Identity.Component == component && r.Identity.Metric == metric)?.Value;

            var name = Gpu(group.Key) is { } device && overview is not null ? overview.GpuName(device)
                : Device("asus-astral", group.Key)?.Name ?? group.Key;
            return new(Id(group.Key), name, Value(SensorComponent.GpuBoard, SensorMetric.Power),
                Value(SensorComponent.GpuCore, SensorMetric.Temperature),
                details ? Value(SensorComponent.GpuCore, SensorMetric.Utilization) : null,
                details ? Value(SensorComponent.GpuMemory, SensorMetric.MemoryUsed) : null,
                details ? Value(SensorComponent.GpuMemory, SensorMetric.MemoryTotal) : null,
                details ? Value(SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit) : null);
        }

        var warnings = (
                from state in snapshot.Warnings?.States ?? []
                where state.Phase == WarningPhase.Active
                let alert = notify && snapshot.Warnings?.NotificationsEnabled == true && state.NotificationSequence > 0
                where monitor || alert
                let source = new FleetSource(state.PluginId, state.DeviceId, state.ConnectorId)
                select new FleetWarning(state.EpisodeId, source, monitor ? Target(source) : null, state.Title, state.Detail, state.StartedAt, alert)
            )
            .ToList();

        return new(monitor ? [.. cards.Select(Card).DistinctBy(card => card.Id).Take(128)] : [],
            [.. warnings.Take(256)], monitor && details
                ?
                [
                    .. valid
                        .Where(r => r.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin or SensorComponent.GpuConnector)
                        .GroupBy(r => new FleetSource(r.Identity.PluginId, r.Identity.DeviceId, r.Identity.ConnectorId))
                        .Where(group => group.Any(r => r.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin))
                        .Take(256)
                        .Select(Pins)
                ]
                : null);

        FleetMonitor Pins(IGrouping<FleetSource, SensorReading> group)
        {
            var source = group.Key;
            var name = Device(source.PluginId, source.DeviceId)?.Name ?? source.DeviceId;

            var currents = Enumerable.Range(1, 6)
                .Select(pin => group.FirstOrDefault(r => r.Identity.Channel == pin && r.Identity.Metric == SensorMetric.Current)?.Value)
                .ToArray();

            var voltage = group.FirstOrDefault(r => r.Identity is { Component: SensorComponent.GpuConnector, Metric: SensorMetric.Voltage })?.Value;
            var limit = snapshot.PinWarningLimits?.FirstOrDefault(item => item.PluginId == source.PluginId &&
                                                                          item.DeviceId == source.DeviceId && item.ConnectorId == source.ConnectorId);
            return new(source, Target(source), name, currents, voltage, limit?.OvercurrentAmperes);
        }

        HardwareDevice? Device(string plugin, string address) => devices.FirstOrDefault(d =>
            d.PluginId == plugin && d.DeviceId.Equals(address, StringComparison.OrdinalIgnoreCase));
    }
}
