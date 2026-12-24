using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.Asus.Contracts;
using System.Collections.ObjectModel;
using System.Text.Json;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Infrastructure;
using RTXLens.Presentation.Settings;

namespace RTXLens.Presentation.Telemetry;

public sealed class DashboardViewModel : ObservableObject
{
    private ConfigurationSnapshot? _configuration;
    private SensorSnapshot? _lastSnapshot;
    private AppPreferences _preferences = new();

    public ObservableCollection<Contracts.Warnings.WarningState> CurrentWarnings { get; } = [];

    public string WarningBanner
    {
        get;
        private set
        {
            if (Set(ref field, value))
            {
                Raise(nameof(HasWarningBanner));
            }
        }
    } = string.Empty;

    public bool HasWarningBanner => WarningBanner.Length > 0;
    public bool HasWarningSnapshot { get; private set; }
    public string WarningSummary { get; private set; } = "Waiting for shared warning state";
    public ObservableCollection<HardwarePanelViewModel> Panels { get; } = [];
    public GpuStatusViewModel GpuStatus { get; } = new();
    public Func<string, string, string>? DeviceName { get; set; }
    public Func<HardwarePanelViewModel, (string Psu, int Connector)?>? ComparisonSource { get; set; }
    public Action<HardwarePanelViewModel, string, string?>? DeviceSelected { get; set; }

    public void SetDisplay(string plugin, string? device, string? connector = null)
    {
        if (Panels.FirstOrDefault(item => item.Id == plugin) is { } panel)
        {
            panel.SelectDevice(device);

            if (panel.IsMsi)
            {
                panel.Msi.SelectedConnector = connector;
            }
        }
    }

    public Func<string, string, string?>? FindMsiGpu { get; set; }
    public Func<string, (string Id, string Name)?>? FindWireViewGpu { get; set; }
    public ObservableCollection<HardwarePanelViewModel> ReportingPanels { get; } = [];
    public bool HasAlternativeGpuStatus { get; private set; }

    public string PluginWarning
    {
        get;
        private set
        {
            if (Set(ref field, value))
            {
                Raise(nameof(HasPluginWarning));
            }
        }
    } = string.Empty;

    public bool HasPluginWarning => !string.IsNullOrEmpty(PluginWarning);

    public string Connection
    {
        get;
        set => Set(ref field, value);
    } = "Connecting…";

    public string Summary
    {
        get;
        private set => Set(ref field, value);
    } = "Discovering plugins";

    public HardwarePanelViewModel? SelectedPanel
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field?.IsSelected = false;

            if (Set(ref field, value) && value is not null)
            {
                value.IsSelected = true;
            }
        }
    }

    public void SetCatalog(PluginCatalog catalog)
    {
        foreach (var panel in Panels.Where(panel => catalog.Plugins.All(plugin => plugin.Id != panel.Id)).ToArray())
        {
            Panels.Remove(panel);
        }

        foreach (var plugin in catalog.Plugins)
        {
            if (Panels.All(panel => panel.Id != plugin.Id))
            {
                Panels.Add(new HardwarePanelViewModel(plugin));
            }
            else
            {
                Panels.First(panel => panel.Id == plugin.Id).UpdateDiscovery(plugin);
            }
        }

        if (SelectedPanel is not null && !Panels.Contains(SelectedPanel))
        {
            SelectedPanel = null;
        }

        Summary = $"{Panels.Count} plugins installed";

        ConfigurePanels();
        RefreshReportingPanels();
        RefreshPsuComparisons(DateTimeOffset.UtcNow);
    }

    public void SetConfiguration(ConfigurationSnapshot configuration)
    {
        _configuration = configuration;

        ConfigurePanels();
        RefreshReportingPanels();
        RefreshPsuComparisons(DateTimeOffset.UtcNow);
    }

    public void SelectDevice(HardwarePanelViewModel panel, string deviceId, string? connector = null)
    {
        if (_lastSnapshot is not { } snapshot || !panel.DeviceIds.Contains(deviceId))
        {
            return;
        }

        SetDisplay(panel.Id, deviceId, connector);

        DeviceSelected?.Invoke(panel, deviceId, connector);
        Apply(snapshot, _preferences, DateTimeOffset.UtcNow, detailPanelId: panel.Id);
    }

    public void Apply(SensorSnapshot snapshot, AppPreferences preferences, DateTimeOffset now, bool updateDetails = true, string? detailPanelId = null)
    {
        if (_configuration is { } configured)
        {
            var options = configured.Configuration.Plugins.GetValueOrDefault(AsusIdentity.Id)?.Options?.Deserialize(ClientJsonContext.Default.AsusOptions)
                ?? new RTXLens.Plugins.Asus.Contracts.Configuration.AsusOptions();

            preferences = preferences with { CoreTemperatureWarningC = options.EffectiveCoreTemperatureWarningC, MemoryTemperatureWarningC = options.EffectiveMemoryTemperatureWarningC };
        }

        var states = snapshot.Warnings?.States ?? [];
        for (var index = CurrentWarnings.Count - 1; index >= states.Length; index--)
        {
            CurrentWarnings.RemoveAt(index);
        }

        for (var index = 0; index < states.Length; index++)
        {
            if (index >= CurrentWarnings.Count)
            {
                CurrentWarnings.Add(states[index]);
            }
            // ReSharper disable once RedundantCheckBeforeAssignment
            else if (CurrentWarnings[index] != states[index])
            {
                CurrentWarnings[index] = states[index];
            }
        }

        if (states.Length == 0)
        {
            WarningBanner = string.Empty;
        }
        else
        {
            var first = states.FirstOrDefault(s => s.Phase == Contracts.Warnings.WarningPhase.Active) ?? states[0];

            var phase = first.Phase switch
            {
                Contracts.Warnings.WarningPhase.Active => "",
                Contracts.Warnings.WarningPhase.Recovering => " · Recovering",
                _ => " · Unable to verify"
            };

            var count = states.Length > 1 ? $" (+{states.Length - 1} more)" : "";
            WarningBanner = $"{first.Title} · {first.Detail}{phase}{count}";
        }

        HasWarningSnapshot = snapshot.Warnings is not null;

        WarningSummary = !HasWarningSnapshot
            ? "Update the backend service to enable shared warning policies."
            : states.Length == 0 ? "No active warnings" : $"{states.Length} warning conditions - shared service state";

        Raise(nameof(WarningSummary));

        _lastSnapshot = snapshot;
        _preferences = preferences;

        foreach (var panel in Panels)
        {
            panel.Apply(snapshot, preferences, now, updateDetails && (detailPanelId is null || detailPanelId == panel.Id));
        }

        RefreshReportingPanels();

        if (updateDetails && (detailPanelId != MsiIdentity.Id || Panels.Any(panel => panel is { IsMsi: true, Msi.HideInactiveConnector: true } or { IsMsi: true, Msi.SelectedConnector: not null })))
        {
            var activePanel = detailPanelId ?? SelectedPanel?.Id;
            var gpuPanel = activePanel == AsusIdentity.Id ? AsusIdentity.Id : NvidiaIdentity.Id;
            var deviceId = Panels.FirstOrDefault(panel => panel.Id == gpuPanel)?.DisplayedDeviceId;

            if (activePanel == WireViewIdentity.Id && Panels.FirstOrDefault(panel => panel.IsWireView)?.DisplayedDeviceId is { } meter)
            {
                if (FindWireViewGpu is { } resolve)
                {
                    deviceId = resolve(meter)?.Id;
                }
            }

            var msi = Panels.FirstOrDefault(panel => panel.IsMsi);
            if (activePanel == MsiIdentity.Id && FindMsiGpu is { } find && msi is { DisplayedDeviceId: { } psu, Msi.SingleActiveConnector: { } connector })
            {
                deviceId = find(psu, connector);
            }

            switch (activePanel)
            {
                case MsiIdentity.Id when FindMsiGpu is not null && deviceId is null:
                    GpuStatus.Clear("Assign this connector to a GPU under Hardware associations.");
                    break;
                case WireViewIdentity.Id when FindWireViewGpu is not null && deviceId is null:
                    GpuStatus.Clear("Assign this WireView to a GPU under Hardware associations.");
                    break;
                default:
                    var label = deviceId is not null && Panels.Any(item => item is { IsNvidia: true, DeviceIds.Length: > 1 })
                        ? DeviceName?.Invoke(NvidiaIdentity.Id, deviceId)
                        : null;
                    
                    GpuStatus.Apply(snapshot, _configuration, preferences, now, deviceId, label);
                    break;
            }
        }

        if (updateDetails)
        {
            RefreshPsuComparisons(now);
        }
    }

    public void RefreshFreshness(DateTimeOffset now, AppPreferences preferences)
    {
        GpuStatus.MarkExpired(now);
        _preferences = preferences;

        foreach (var panel in Panels)
        {
            panel.MarkExpired(now, preferences);
        }

        RefreshReportingPanels();
        RefreshPsuComparisons(now);
    }

    public void Disconnect(AppPreferences preferences)
    {
        GpuStatus.Clear();

        if (CurrentWarnings.Count > 0)
        {
            WarningBanner = $"Unable to verify · {CurrentWarnings[0].Title} · Service disconnected";
            for (var i = 0; i < CurrentWarnings.Count; i++)
            {
                var last = CurrentWarnings[i];
                if (last.Phase != Contracts.Warnings.WarningPhase.Unavailable)
                {
                    CurrentWarnings[i] = last with { Phase = Contracts.Warnings.WarningPhase.Unavailable };
                }
            }
        }

        HasWarningSnapshot = false;
        WarningSummary = "Service unavailable - warning recovery cannot be evaluated.";

        Raise(nameof(WarningSummary));

        _lastSnapshot = null;
        _preferences = preferences;

        foreach (var panel in Panels)
        {
            panel.MarkDisconnected(preferences);
        }

        RefreshReportingPanels();
        RefreshPsuComparisons(DateTimeOffset.UtcNow);
    }

    public void UpdateFanPreview(MsiPanelViewModel preview, string? deviceId, DateTimeOffset now)
    {
        var readings = _lastSnapshot?.AllSensors().Where(item => item.Identity.PluginId == MsiIdentity.Id) ?? [];
        var staleAfter = _configuration?.Configuration.Plugins.GetValueOrDefault(MsiIdentity.Id)?.StaleAfterMs ?? 5000;

        preview.Update([.. readings.Where(item => deviceId is null || item.Identity.DeviceId == deviceId)], _preferences, now, staleAfter);
    }

    private void RefreshPsuComparisons(DateTimeOffset now)
    {
        var source = Panels.FirstOrDefault(panel => panel.IsMsi);
        var staleAfterMs = _configuration?.Configuration.Plugins.GetValueOrDefault(MsiIdentity.Id)?.StaleAfterMs ?? 5000;

        var readings = source is { Enabled: true, IsReporting: true, State: "Ready" } && _lastSnapshot is { } snapshot
            ? snapshot.AllSensors().Where(reading => reading is
                {
                    Identity: { PluginId: MsiIdentity.Id, Component: SensorComponent.PsuPin, Metric: SensorMetric.Current },
                    Unit: SensorUnit.Amperes, Quality: ReadingQuality.Valid, Value: { } value and >= 0
                } && double.IsFinite(value) && now - reading.ObservedAt <= TimeSpan.FromMilliseconds(staleAfterMs)).ToArray()
            : [];

        foreach (var panel in Panels.Where(panel => panel.IsWireView || panel.IsAsus))
        {
            var match = ComparisonSource?.Invoke(panel);
            var device = ComparisonSource is null && source?.HasUnambiguousDevice == true ? source.DisplayedDeviceId : match?.Psu;
            var name = device is not null && source?.DeviceIds.Length > 1 ? DeviceName?.Invoke(MsiIdentity.Id, device) ?? device : "MSI PSU";

            panel.UpdatePsuComparison([.. readings.Where(reading => reading.Identity.DeviceId == device)], _preferences, match?.Connector, name);
        }
    }

    private void RefreshReportingPanels()
    {
        var available = Panels.Where(panel => panel is { Enabled: true, IsReporting: true }).ToArray();
        HasAlternativeGpuStatus = available.Any(panel => panel.IsWireView || panel.IsAsus);

        var reporting = available.Where(panel => !panel.IsNvidia || _preferences.ShowSeparateGpuStatusTab || !HasAlternativeGpuStatus)
            .OrderBy(panel => panel.Id switch
            {
                WireViewIdentity.Id => 0,
                AsusIdentity.Id => 1,
                MsiIdentity.Id => 2,
                NvidiaIdentity.Id => 3,
                _ => 4
            })
            .ThenBy(panel => panel.Id, StringComparer.Ordinal)
            .ToArray();

        if (SelectedPanel is not null && !reporting.Contains(SelectedPanel))
        {
            SelectedPanel = null;
        }

        foreach (var panel in ReportingPanels.Except(reporting).ToArray())
        {
            ReportingPanels.Remove(panel);
        }

        for (var index = 0; index < reporting.Length; index++)
        {
            var currentIndex = ReportingPanels.IndexOf(reporting[index]);
            if (currentIndex < 0)
            {
                ReportingPanels.Insert(index, reporting[index]);
            }
            else if (currentIndex != index)
            {
                ReportingPanels.Move(currentIndex, index);
            }
        }

        Summary = $"{Panels.Count} plugins installed · {available.Length} reporting";
        PluginWarning = string.Join(Environment.NewLine, Panels.Where(panel => panel.Enabled && panel.State != "Disabled" && !panel.IsReporting)
            .Select(panel => $"{panel.Name}: {panel.State} · {panel.Message}"));
    }

    private void ConfigurePanels()
    {
        if (_configuration is null)
        {
            return;
        }

        foreach (var panel in Panels)
        {
            if (!_configuration.Configuration.Plugins.TryGetValue(panel.Id, out var settings))
            {
                continue;
            }

            var options = panel.IsAsus && settings.Options is { } json ? json.Deserialize(ClientJsonContext.Default.AsusOptions) : null;
            panel.Enabled = settings.Enabled;

            panel.Configure(settings.StaleAfterMs, panel.IsAsus ? options?.WireOvercurrentAmperageThreshold ?? 9.2 : null);

            if (panel.IsMsi)
            {
                panel.Msi.HideInactiveConnector = settings.Options?.Deserialize(ClientJsonContext.Default.MsiOptions)?.HideInactiveConnector == true;
            }
        }
    }
}
