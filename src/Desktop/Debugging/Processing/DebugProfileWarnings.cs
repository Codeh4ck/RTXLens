using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Warnings;
using RTXLens.Debugging.Models;
using RTXLens.Debugging.ViewModels;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.Asus.Contracts.Warnings;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Presentation.Telemetry;
using RTXLens.Warnings;

namespace RTXLens.Debugging.Processing;

internal sealed class DebugProfileWarnings
{
    private readonly DebugPluginViewModel[] _plugins;
    private readonly DeviceWarningEvaluator _evaluator;
    private readonly DebugGpuWorkstation _workstation;

    private static readonly ConnectorWarningLimits Defaults = ConnectorWarningLimits.From(SettingsProfile.Rtx5090);
    private static readonly DeviceWarningProfileCatalog Offline = new([AsusIdentity.Hardware.PinProfiles!.DefaultProfile!], [], Defaults, Defaults,
        "5090", new());

    public DebugProfileWarnings(DebugPluginViewModel[] plugins, DebugGpuWorkstation workstation)
    {
        _workstation = workstation;
        _plugins = plugins;
        _evaluator = new DeviceWarningEvaluator(FindSimulatedHardware, EvaluatesPinsLocally);
    }

    public DeviceWarningProfileCatalog? Saved { get; set; }
    public DeviceWarningProfile[]? LocalProfiles { get; set; }

    private bool IsWorkstationSource(string id) => _workstation.Enabled && (id == AsusIdentity.Id || (id == WireViewIdentity.Id && _workstation.WireViews().Any()));

    private bool EvaluatesPinsLocally(string pluginId, string? connector) => IsWorkstationSource(pluginId)
        || _plugins.Any(plugin => plugin.Id == pluginId && plugin.Mode != DebugSourceMode.Live && UsesSimulatedPins(plugin, connector));

    public DeviceWarningProfileCatalog CreateCatalog()
    {
        var catalog = Saved ?? Offline;

        var targets = _workstation.Devices()
            .Where(item => item.Astral)
            .Select(item => new WarningProfileTarget(AsusIdentity.Id, item.Id, $"{item.Name} · {item.Id}"))
            .Concat(_workstation.WireViews().Select(meter => new WarningProfileTarget(WireViewIdentity.Id,
                meter.Editor.DeviceId, $"WireView · {meter.Editor.Name}")))
            .Concat(catalog.Targets)
            .DistinctBy(item => (item.PluginId, item.DeviceId));

        var power = catalog.PowerTargets.ToList();

        foreach (var card in _workstation.Cards.Where(card => card.Connected))
        {
            if (card.PowerLimits is { MinimumPowerLimitWatts: { } min, MaximumPowerLimitWatts: { } max })
            {
                power.Add(new(card.Device.Id, card.Name, (uint)(min * 1000), (uint)(max * 1000)));
            }
        }

        return catalog with
        {
            Profiles = LocalProfiles ?? catalog.Profiles,
            Targets = [.. targets],
            PowerTargets = [.. power],
            HeldLimits = [],
            Sources = new(catalog.Sources ?? LegacyHardwareCatalog.Sources)
            {
                [AsusIdentity.Id] = AsusIdentity.Hardware,
                [WireViewIdentity.Id] = WireViewIdentity.Hardware
            }
        };
    }

    public SensorSnapshot Apply(SensorSnapshot snapshot, ServiceConfiguration configuration, WarningEngine engine, SensorSnapshot? live)
    {
        var catalog = _workstation.Enabled ? Saved ?? Offline : Saved;
        if (catalog is null)
        {
            return snapshot with
            {
                PinWarningLimits = live?.PinWarningLimits?.Where(limit => !_plugins.Any(plugin => plugin.Id == limit.PluginId && plugin.IsSimulated)).ToArray(),
                Warnings = engine.Evaluate(snapshot, configuration, snapshot.Timestamp)
            };
        }

        var profiles = (LocalProfiles ?? catalog.Profiles).Where(profile => profile.Enabled).ToLookup(profile => profile.PluginId);
        var active = new List<DeviceWarningProfile>();

        foreach (var source in profiles.Where(group => IsWorkstationSource(group.Key)))
        {
            active.AddRange(source.Select(profile => profile with { ShutdownAfterSeconds = null }));
        }

        foreach (var plugin in _plugins.Where(plugin => plugin.Mode != DebugSourceMode.Live && !IsWorkstationSource(plugin.Id)))
        {
            foreach (var profile in profiles[plugin.Id].Where(profile => UsesSimulatedPins(plugin, profile.ConnectorId)))
            {
                var device = profile.DeviceId;

                if (device is not null && plugin.IsSimulated && plugin.DeviceId == "debug-" + plugin.Id && !(_workstation.Enabled && plugin.Id == WireViewIdentity.Id))
                {
                    var targets = profiles[plugin.Id]
                        .Where(p => p.ConnectorId == profile.ConnectorId && p.DeviceId is not null)
                        .Select(p => p.DeviceId)
                        .Distinct(StringComparer.Ordinal)
                        .Take(2)
                        .ToArray();

                    if (targets.Length == 1)
                    {
                        device = plugin.DeviceId;
                    }
                }

                active.Add(profile with { DeviceId = device, ShutdownAfterSeconds = null });
            }
        }

        var evaluation = _evaluator.Evaluate(snapshot, configuration, [.. active], catalog.Defaults, catalog.AstralDefaults, catalog.AstralDefaultsByDevice);
        var result = evaluation.Snapshot;

        // The local evaluator only publishes limits for simulated pins. Keep the service limits for untouched connectors
        if (live?.PinWarningLimits is { Length: > 0 } limits)
        {
            result = result with
            {
                PinWarningLimits = [.. result.PinWarningLimits!, .. limits.Where(limit => !EvaluatesPinsLocally(limit.PluginId, limit.ConnectorId))]
            };
        }

        return result with
        {
            Warnings = engine.Evaluate(result, configuration, snapshot.Timestamp, evaluation.Warnings, UsePluginWarning)
        };
    }

    private PluginHardwareMetadata? FindSimulatedHardware(string id)
    {
        if (IsWorkstationSource(id))
        {
            return id == WireViewIdentity.Id ? WireViewIdentity.Hardware : AsusIdentity.Hardware;
        }

        var plugin = _plugins.FirstOrDefault(plugin => plugin.Id == id);
        if (plugin is null || plugin.Mode == DebugSourceMode.Live || (!plugin.IsSimulated && !plugin.Metrics.Any(IsPinOverride)))
        {
            return null;
        }

        var sources = Saved?.Sources ?? LegacyHardwareCatalog.Sources;
        var hardware = sources.GetValueOrDefault(id);

        if (hardware?.PinProfiles is { UpdateDetectionFlags: true } support && (Overrides(plugin, SensorMetric.OvercurrentDetected) || Overrides(plugin, SensorMetric.ImbalanceDetected)))
        {
            return hardware with { PinProfiles = support with { UpdateDetectionFlags = false } };
        }

        return hardware;
    }

    private bool UsePluginWarning(WarningObservation observation)
    {
        var support = FindSimulatedHardware(observation.PluginId)?.PinProfiles;
        if (support?.ReplacePluginWarnings != true && support?.OvercurrentAlert != observation.TypeId)
        {
            return true;
        }

        if (IsWorkstationSource(observation.PluginId))
        {
            return false;
        }

        var plugin = _plugins.First(plugin => plugin.Id == observation.PluginId);
        return observation.TypeId switch
        {
            AsusWarningIds.Overcurrent => Overrides(plugin, SensorMetric.OvercurrentDetected),
            AsusWarningIds.Imbalance => Overrides(plugin, SensorMetric.ImbalanceDetected),
            _ => false
        };
    }

    private static bool UsesSimulatedPins(DebugPluginViewModel plugin, string? connector) =>
        plugin.IsSimulated || plugin.Metrics.Any(metric => (connector is null || metric.Definition.ConnectorId == connector) && IsPinOverride(metric));

    private static bool IsPinOverride(DebugMetricViewModel metric) => metric.Mode != DebugMetricMode.Live
        && metric.Definition.Component is SensorComponent.GpuPin or SensorComponent.PsuPin
        && metric.Definition.Metric is SensorMetric.Current or SensorMetric.Voltage;

    private static bool Overrides(DebugPluginViewModel plugin, SensorMetric kind) =>
        plugin.Metrics.Any(metric => metric.Definition.Metric == kind && metric.Mode != DebugMetricMode.Live);
}
