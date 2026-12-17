using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.Asus.Contracts;
using System.Text.Json;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Monitoring;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging.Catalog;
using RTXLens.Debugging.Models;
using RTXLens.Debugging.Processing;
using RTXLens.Debugging.ViewModels;
using RTXLens.Plugins.Asus.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.WireView.Contracts.Common;
using RTXLens.Presentation.Infrastructure;
using RTXLens.Warnings;

namespace RTXLens.Debugging;

public sealed class DebugSession : ObservableObject
{
    private readonly Core.ConnectorProfileResolver _connectorProfiles = SimulationConnectorProfiles.CreateResolver();
    private readonly ConnectorProfiles _workstationProfiles = new Core.ConnectorProfileResolver(
        [new SimulationConnectorSourceProvider(NvidiaIdentity.Id), new SimulationConnectorSourceProvider(AsusIdentity.Id)]).CreateDefaults();

    private long _revision = 1;
    private long _sequence;
    private PluginCatalog _liveCatalog = new(1, []);
    private ConfigurationSnapshot _liveConfiguration = new(0, new ServiceConfiguration());
    private SensorSnapshot? _liveSnapshot;
    private DeviceConfig? _wireViewConfiguration;
    private string? _wireViewDeviceId;
    private readonly Dictionary<string, PluginSettings> _configurationOverrides = new(StringComparer.Ordinal);
    private readonly DebugAsusAlerts _asus = new();
    private bool _batch;
    private MonitoringOptions? _monitoringOverride;
    private WidgetConfiguration? _widgetOverride;
    private RTXLens.Contracts.Warnings.WarningOptions? _warningOverride;
    private WarningEngine _warningEngine = new(DebugWarningCatalog.Registry);
    private DebugProfileWarnings _profileWarnings;

    public event Action<bool>? Changed;

    public string? SavedWarningProfilesStatus { get; private set => Set(ref field, value); }

    public void ReportWarningProfilesStatus(string status) => SavedWarningProfilesStatus = status;

    public void SetWarningProfiles(DeviceWarningProfileCatalog? catalog, string? status)
    {
        _profileWarnings.Catalog = catalog;
        SavedWarningProfilesStatus = status;

        if (Enabled)
        {
            Changed?.Invoke(false);
        }
    }

    public string LastNotification { get; private set => Set(ref field, value); } = "No debug notifications yet.";

    public DebugPluginViewModel[] Plugins { get; } =
    [
        new(WireViewIdentity.Id, "WireView Pro II"),
        new(AsusIdentity.Id, "ROG Astral"), new(MsiIdentity.Id, "MSI PSU"),
        new(NvidiaIdentity.Id, "GenericNvidia")
    ];

    public void ReportNotification(string title, string message) => LastNotification = "DEBUG · " + title + " · " + message;

    public bool Enabled
    {
        get;
        set
        {
            if (!Set(ref field, value))
            {
                return;
            }

            _wireViewConfiguration = null;
            _wireViewDeviceId = null;

            _asus.Reset();

            _warningEngine = new WarningEngine(DebugWarningCatalog.Registry);
            _profileWarnings = new DebugProfileWarnings(Plugins);
            SavedWarningProfilesStatus = null;
            _revision++;

            Changed?.Invoke(true);
        }
    }

    public DebugGpuWorkstation Workstation { get; } = new();

    public DebugSession()
    {
        Workstation.Changed += structural =>
        {
            if (structural)
            {
                _warningEngine = new WarningEngine(DebugWarningCatalog.Registry);
            }

            Edited(structural, AsusIdentity.Id);
        };
        _profileWarnings = new DebugProfileWarnings(Plugins);
        foreach (var plugin in Plugins)
        {
            plugin.Edited += structural => Edited(structural, plugin.Id);
        }
    }

    private void Edited(bool structural, string? pluginId = null)
    {
        if (_batch)
        {
            return;
        }

        if (structural)
        {
            _revision++;
            if (pluginId == AsusIdentity.Id)
            {
                _asus.Reset();
            }
        }

        Changed?.Invoke(structural);
    }

    public void ReceiveCatalog(PluginCatalog catalog) => _liveCatalog = catalog;

    public void ReceiveConfiguration(ConfigurationSnapshot configuration)
    {
        _liveConfiguration = configuration;
        _revision++;
    }

    public void ReceiveSnapshot(SensorSnapshot? snapshot) => _liveSnapshot = snapshot;

    public void RestartAlerts()
    {
        _asus.Reset();
        Changed?.Invoke(false);
    }

    public void ResetPlugin(string id)
    {
        _batch = true;

        try
        {
            Plugins.Single(plugin => plugin.Id == id).Reset();
            _configurationOverrides.Remove(id);

            if (id == WireViewIdentity.Id)
            {
                _wireViewConfiguration = null;
                _wireViewDeviceId = null;
            }
        }
        finally
        {
            _batch = false;
        }

        Edited(true, id);
    }

    public void ResetAll()
    {
        Enabled = false;
        _batch = true;

        try
        {
            foreach (var plugin in Plugins)
            {
                plugin.Reset();
            }

            Workstation.Reset();
            _configurationOverrides.Clear();
            _monitoringOverride = null;
            _widgetOverride = null;
            _warningOverride = null;
            LastNotification = "No debug notifications yet.";
        }
        finally
        {
            _batch = false;
        }

        Edited(true, AsusIdentity.Id);
    }

    public DeviceConfig? GetSimulatedWireViewConfiguration()
    {
        var wireView = Plugins.Single(plugin => plugin.Id == WireViewIdentity.Id);

        if (!Enabled || wireView is not { IsSimulated: true, Installed: true, Enabled: true, State: PluginState.Ready })
        {
            return null;
        }

        if (_wireViewConfiguration is not null && _wireViewDeviceId == wireView.DeviceId)
        {
            return _wireViewConfiguration;
        }

        _wireViewDeviceId = wireView.DeviceId;
        _wireViewConfiguration = DebugDeviceDefaults.WireView() with { EditToken = Guid.NewGuid().ToString("N") };

        return _wireViewConfiguration;
    }

    public DeviceConfig ApplySimulatedWireViewConfiguration(DeviceConfig changes)
    {
        var current = GetSimulatedWireViewConfiguration() ?? throw new InvalidOperationException("The simulated WireView Pro II is not available.");

        if (changes.EditToken != current.EditToken)
        {
            throw new InvalidOperationException("Simulated settings changed. Refresh before applying your changes.");
        }

        WireViewSettingsValidation.Validate(current, changes, current.FirmwareVersion.GetValueOrDefault());

        _wireViewConfiguration = changes with { EditToken = Guid.NewGuid().ToString("N") };
        return _wireViewConfiguration;
    }

    public void SetConfiguration(ServiceConfiguration configuration, string version)
    {
        if (version != Version)
        {
            throw new InvalidOperationException("Debug configuration changed; reload before applying.");
        }

        if (!configuration.Warnings.IsValid() || !configuration.Monitoring.IsValid() || configuration.Widget?.IsValid() != true || configuration.Plugins.Any(pair => !pair.Value.IsValid()))
        {
            throw new ArgumentException("Invalid debug configuration.");
        }

        _batch = true;

        try
        {
            _configurationOverrides.Clear();

            foreach (var (id, settings) in configuration.Plugins)
            {
                _configurationOverrides[id] = settings;
                if (Workstation.Enabled && id == NvidiaIdentity.Id && settings.Options is { } json)
                {
                    Workstation.Configure(json.Deserialize(ClientJsonContext.Default.GenericNvidiaOptions) ?? new());
                }

                var plugin = Plugins.FirstOrDefault(plugin => plugin.Id == id);
                if (plugin is { IsSimulated: true })
                {
                    plugin.Enabled = settings.Enabled;
                }
            }

            _widgetOverride = configuration.Widget;
            _warningOverride = configuration.Warnings;

            _monitoringOverride = new MonitoringOptions
            {
                ConnectorProfiles = configuration.Monitoring.ConnectorProfiles,
                StreamIntervalMs = configuration.Monitoring.StreamIntervalMs,
                EventLogRetentionDays = configuration.Monitoring.EventLogRetentionDays,
                EventLogStorageMb = configuration.Monitoring.EventLogStorageMb,
                Selections = [.. configuration.Monitoring.Selections]
            };
        }
        finally
        {
            _batch = false;
        }

        Edited(true);
    }

    private string Version => "debug:" + _revision;

    public DebugFrame Compose(DateTimeOffset now)
    {
        if (!Enabled)
        {
            throw new InvalidOperationException("Debug simulation is disabled.");
        }

        var catalog = _liveCatalog.Plugins.Select(plugin => plugin with { Warnings = DebugWarningCatalog.ForPlugin(plugin.Id) }).ToList();
        var readings = _liveSnapshot?.Sensors.ToList() ?? [];
        var health = _liveSnapshot?.Plugins.ToList() ?? [];
        var alerts = _liveSnapshot?.Alerts.ToList() ?? [];
        var settings = new Dictionary<string, PluginSettings>(_liveConfiguration.Configuration.Plugins, StringComparer.Ordinal);

        foreach (var (id, value) in _configurationOverrides)
        {
            settings[id] = value;
        }

        if (Workstation.Enabled)
        {
            var nvidia = settings.GetValueOrDefault(NvidiaIdentity.Id) ?? Defaults(NvidiaIdentity.Id);
            var options = Workstation.Selection(nvidia.Options?.Deserialize(ClientJsonContext.Default.GenericNvidiaOptions) ?? new());
            var gpu = Workstation.Poll(now, TimeSpan.FromMilliseconds(nvidia.StaleAfterMs));
            var asus = settings.GetValueOrDefault(AsusIdentity.Id) ?? Defaults(AsusIdentity.Id);
            var pinOptions = (asus.Options?.Deserialize(ClientJsonContext.Default.AsusOptions) ?? new AsusOptions()) with { DeviceId = gpu?.DeviceId };

            ReplaceGpu(NvidiaIdentity.Id, nvidia with { Options = JsonSerializer.SerializeToElement(options, ClientJsonContext.Default.GenericNvidiaOptions) },
                gpu?.Readings ?? []);
            var pins = gpu is null ? [] : DebugGpuWorkstation.AstralReadings(gpu);
            if (gpu is not null && pins.Count > 0)
            {
                var plugin = Plugins.Single(item => item.Id == AsusIdentity.Id);
                var pinAlerts = _asus.Evaluate(plugin, pins, gpu.DeviceId, pinOptions, now, asus.StaleAfterMs);
                ReplaceGpu(AsusIdentity.Id, asus with { Options = JsonSerializer.SerializeToElement(pinOptions, ClientJsonContext.Default.AsusOptions) }, pins);
                alerts.AddRange(pinAlerts);
            }
            else
            {
                _asus.Reset();
                ReplaceGpu(AsusIdentity.Id, asus, []);
            }

            void ReplaceGpu(string id, PluginSettings pluginSettings, IReadOnlyCollection<SensorReading> sensors)
            {
                catalog.RemoveAll(item => item.Id == id);
                health.RemoveAll(item => item.PluginId == id);
                alerts.RemoveAll(item => item.PluginId == id);
                readings.RemoveAll(item => item.Identity.PluginId == id);
                settings[id] = pluginSettings with { Enabled = true, AutomaticallyDisabled = false };
                var ready = sensors.Count > 0;
                var state = ready ? PluginState.Ready : PluginState.NoDevice;
                var message = gpu?.Error ?? gpu?.Name ?? "Simulated GPU unavailable";
                catalog.Add(new PluginInfo(id, id == NvidiaIdentity.Id ? NvidiaIdentity.DisplayName : "ROG Astral",
                    true, state, ready ? now : null, message, Capabilities(id)) { Warnings = DebugWarningCatalog.ForPlugin(id) });
                health.Add(new PluginHealth(id, state, ready ? now : null, message));
                readings.AddRange(sensors);
            }
        }

        foreach (var plugin in Plugins)
        {
            if (plugin.Mode == DebugSourceMode.Live || (Workstation.Enabled && plugin.Id is AsusIdentity.Id or NvidiaIdentity.Id))
            {
                continue;
            }

            var info = catalog.FirstOrDefault(info => info.Id == plugin.Id);
            if (plugin.Mode == DebugSourceMode.Override && info is null)
            {
                continue;
            }

            var baseline = readings.Where(reading => reading.Identity.PluginId == plugin.Id).ToArray();
            readings.RemoveAll(reading => reading.Identity.PluginId == plugin.Id);

            if (plugin.IsSimulated)
            {
                catalog.RemoveAll(catalogItem => catalogItem.Id == plugin.Id);
                health.RemoveAll(item => item.PluginId == plugin.Id);
                alerts.RemoveAll(item => item.PluginId == plugin.Id);

                if (!plugin.Installed)
                {
                    settings.Remove(plugin.Id);
                    continue;
                }

                var state = plugin.Enabled ? plugin.State : PluginState.Disabled;

                info = new PluginInfo(plugin.Id, plugin.Name, plugin.Enabled, state, state == PluginState.Ready ? now : null,
                    "DEBUG simulated plugin", Capabilities(plugin.Id)) { Warnings = DebugWarningCatalog.ForPlugin(plugin.Id) };

                catalog.Add(info);
                health.Add(new PluginHealth(plugin.Id, state, state == PluginState.Ready ? now : null, info.Message));

                settings[plugin.Id] = (settings.GetValueOrDefault(plugin.Id) ?? Defaults(plugin.Id)) with { Enabled = plugin.Enabled };

                if (state != PluginState.Ready)
                {
                    if (plugin.Id == AsusIdentity.Id)
                    {
                        _asus.Reset();
                    }

                    continue;
                }
            }

            var device = plugin.IsSimulated ? plugin.DeviceId : baseline.FirstOrDefault()?.Identity.DeviceId;
            if (device is null)
            {
                continue;
            }

            var stateHealth = health.FirstOrDefault(item => item.PluginId == plugin.Id);
            var staleAfterMs = settings.GetValueOrDefault(plugin.Id)?.StaleAfterMs ?? 5000;
            var ready = info!.Enabled && stateHealth is { State: PluginState.Ready, LastSuccessAt: { } success } && now - success <= TimeSpan.FromMilliseconds(staleAfterMs);

            if (!ready)
            {
                readings.AddRange(baseline);
                if (plugin.Id == AsusIdentity.Id)
                {
                    _asus.Reset();
                }

                continue;
            }

            var effective = DebugReadingBuilder.Build(plugin, baseline, device, now).ToList();
            if (plugin is { IsSimulated: true, Id: MsiIdentity.Id } && _configurationOverrides.TryGetValue(plugin.Id, out var msiSettings))
            {
                var options = msiSettings.Options?.Deserialize(ClientJsonContext.Default.MsiOptions) ?? new MsiOptions();
                if (options.FanControl != MsiFanControl.Unmanaged)
                {
                    foreach (var metric in plugin.Metrics.Where(metric => metric is { Mode: DebugMetricMode.Live, Definition.Metric: SensorMetric.FanAutomatic or SensorMetric.FanDuty }))
                    {
                        var index = effective.FindIndex(reading => metric.Definition.Matches(reading.Identity));
                        effective[index] = effective[index] with
                        {
                            Value = metric.Definition.Metric == SensorMetric.FanAutomatic
                                ? options.FanControl == MsiFanControl.Automatic ? 1 : 0
                                : options.FanControl == MsiFanControl.Manual ? options.FanDutyPercent : 0
                        };
                    }
                }
            }

            if (plugin.Id == AsusIdentity.Id && (plugin.IsSimulated || plugin.Metrics.Any(metric =>
                    metric.Mode != DebugMetricMode.Live &&
                    (metric.Definition.Metric is SensorMetric.ImbalanceDetected or SensorMetric.ImbalancePercentage
                        or SensorMetric.OvercurrentDetected || metric.Definition is
                        { Component: SensorComponent.GpuPin, Metric: SensorMetric.Current }))))
            {
                alerts.RemoveAll(alert => alert.PluginId == plugin.Id);

                var options = settings.GetValueOrDefault(plugin.Id)?.Options?.Deserialize(ClientJsonContext.Default.AsusOptions) ?? new AsusOptions();
                alerts.AddRange(_asus.Evaluate(plugin, effective, device, options, now, staleAfterMs));
            }

            readings.AddRange(effective);
        }

        var sourceMonitoring = _monitoringOverride ?? _liveConfiguration.Configuration.Monitoring;

        var monitoring = new MonitoringOptions
        {
            // A live external meter has no physical association with a virtual GPU.
            ConnectorProfiles = Workstation.Enabled ? _workstationProfiles : sourceMonitoring.ConnectorProfiles,
            StreamIntervalMs = sourceMonitoring.StreamIntervalMs,
            EventLogRetentionDays = sourceMonitoring.EventLogRetentionDays,
            EventLogStorageMb = sourceMonitoring.EventLogStorageMb,
            Selections = [.. sourceMonitoring.Selections]
        };

        var configuration = new ConfigurationSnapshot(_revision, _liveConfiguration.Configuration
                with { Widget = _widgetOverride ?? _liveConfiguration.Configuration.Widget, Plugins = settings, Monitoring = monitoring,
                    Warnings = _warningOverride ?? _liveConfiguration.Configuration.Warnings }, Version: Version);

        var usable = readings
            .Where(reading => reading.Quality == ReadingQuality.Valid &&
                              health.Any(plugin => plugin.PluginId == reading.Identity.PluginId && plugin.State == PluginState.Ready) &&
                              now - reading.ObservedAt <=
                              TimeSpan.FromMilliseconds(settings.GetValueOrDefault(reading.Identity.PluginId)?.StaleAfterMs ?? 5000))
            .ToDictionary(reading => reading.Identity.Key, StringComparer.Ordinal);

        var selections = monitoring.Selections.Select(selection => Core.SourceResolver.Resolve(selection, usable)).ToArray();
        var snapshot = new SensorSnapshot(1, ++_sequence, now, [.. readings], [.. health], selections, _revision) { Alerts = [.. alerts] };

        snapshot = _connectorProfiles.Resolve(snapshot, configuration.Configuration);
        snapshot = _profileWarnings.Apply(snapshot, configuration.Configuration, _warningEngine);

        foreach (var plugin in Plugins)
        {
            foreach (var metric in plugin.Metrics)
            {
                var live = _liveSnapshot?.Sensors.FirstOrDefault(reading => reading.Identity.PluginId == plugin.Id && metric.Definition.Matches(reading.Identity));
                metric.UpdateLive(live is { Quality: ReadingQuality.Valid } ? live.Value : null);

                var effective = snapshot.Sensors.FirstOrDefault(reading => reading.Identity.PluginId == plugin.Id && metric.Definition.Matches(reading.Identity));
                metric.UpdateEffective(effective?.Value, effective?.Quality.ToString() ?? DebugMetricViewModel.NotReported);
            }
        }

        return new DebugFrame(new PluginCatalog(1, [.. catalog]), configuration, snapshot);
    }

    private static PluginSettings Defaults(string id) => new()
    {
        Options = id switch
        {
            AsusIdentity.Id => JsonSerializer.SerializeToElement(new AsusOptions(), ClientJsonContext.Default.AsusOptions),
            NvidiaIdentity.Id => JsonSerializer.SerializeToElement(new RTXLens.Plugins.GenericNvidia.Contracts.Configuration.GenericNvidiaOptions(), ClientJsonContext.Default.GenericNvidiaOptions),
            MsiIdentity.Id => JsonSerializer.SerializeToElement(new MsiOptions(), ClientJsonContext.Default.MsiOptions),
            _ => null
        }
    };

    private static PluginCapability[] Capabilities(string id) => id == WireViewIdentity.Id
        ?
        [
            PluginCapability.Telemetry, PluginCapability.Configuration, PluginCapability.Restart, PluginCapability.DeviceConfigurationRead,
            PluginCapability.FaultClear
        ]
        : [PluginCapability.Telemetry, PluginCapability.Configuration, PluginCapability.Restart, PluginCapability.DeviceSelection];
}