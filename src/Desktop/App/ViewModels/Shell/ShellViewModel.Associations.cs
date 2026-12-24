using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using RTXLens.Client.Http;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Presentation.Telemetry;

namespace RTXLens.App.ViewModels.Shell;

internal sealed partial class ShellViewModel
{
    private readonly Dictionary<(string Device, string Connector), DateTimeOffset> _currentSince = [];

    private IMonitoringApi? _associationApi;
    private string? _topology;
    private string? _dismissedTopology;
    private bool _requiresRestoration;
    public bool CanDismissAssociations => !_requiresRestoration;
    private int _associationRequest;
    private DateTimeOffset _nextInventoryCheck;

    [ObservableProperty]
    public partial bool ShowAssociationPrompt { get; private set; }

    [ObservableProperty]
    public partial string AssociationPrompt { get; private set; } = "";

    [ObservableProperty]
    public partial AssociationOverview? Associations { get; private set; }

    internal SensorSnapshot? IdentificationSnapshot { get; private set; }

    internal HashSet<MonitorSource> AutomaticSources { get; private set; } = [];

    internal HardwareDevice? AssociatedGpu(string plugin, string address, string? connector = null)
    {
        var overview = Associations;
        var saved = overview?.Resolve(plugin, address, connector);

        if (saved is not null || overview is null || AutomaticSources.Count == 0)
        {
            return saved;
        }

        var monitor = overview.Inventory.Devices.FirstOrDefault(device => device.PluginId == plugin && device.DeviceId == address);

        return monitor?.HardwareId is { } id && AutomaticSources.Contains(new(plugin, id, connector))
            ? overview.Inventory.Devices.Single(device => device.PluginId == NvidiaIdentity.Id)
            : null;
    }

    public void DismissAssociations()
    {
        _dismissedTopology = _topology;
        ShowAssociationPrompt = false;
    }

    private void CheckAssociations(SensorSnapshot snapshot, DateTimeOffset now)
    {
        var api = Api;

        if (!ReferenceEquals(_associationApi, api))
        {
            _associationApi = api;
            _virtualDisplays.Clear();

            _virtualComparisons = IsSimulation ? Preferences.PinComparisons : null;
            _currentSince.Clear();

            if (!IsSimulation)
            {
                Dashboard.FindWireViewGpu = null;
            }

            _topology = null;

            AutomaticSources.Clear();
            Recorder.SetDevices(null, AutomaticSources);

            Associations = null;
            Dashboard.FindMsiGpu = null;
            _dismissedTopology = null;
            ShowAssociationPrompt = false;
            _nextInventoryCheck = default;
        }

        if (now < _nextInventoryCheck)
        {
            return;
        }

        _nextInventoryCheck = now.AddSeconds(3);

        if (Associations is { } overview)
        {
            var automatic = ConnectionMatcher.AutomaticSources(overview, snapshot, now);
            if (!AutomaticSources.SetEquals(automatic))
            {
                AutomaticSources = automatic;
                Recorder.SetDevices(overview, automatic);

                OnPropertyChanged(nameof(Associations));
            }
        }

        var devices = snapshot.AllSensors()
            .Select(item => item.Identity)
            .Where(item => item.PluginId is NvidiaIdentity.Id or WireViewIdentity.Id or MsiIdentity.Id)
            .Select(item => (item.PluginId, item.DeviceId))
            .Distinct()
            .Order()
            .ToArray();

        var active = snapshot
            .AllSensors()
            .Where(item => item is
            {
                Identity: { PluginId: MsiIdentity.Id, Component: SensorComponent.PsuConnector, Metric: SensorMetric.Current, ConnectorId: not null },
                Quality: ReadingQuality.Valid, Value: > 0.1
            } && now - item.ObservedAt < TimeSpan.FromSeconds(5))
            .Select(item => (item.Identity.DeviceId, item.Identity.ConnectorId!))
            .ToHashSet();

        foreach (var source in _currentSince.Keys.Where(item => !active.Contains(item)).ToArray())
        {
            _currentSince.Remove(source);
        }

        foreach (var source in active)
        {
            _currentSince.TryAdd(source, now);
        }

        var key = string.Join("|", devices) + "#" + string.Join("|", ReportingConnectors(now).Order());
        if (key == _topology)
        {
            return;
        }

        _topology = key;
        if (devices.Length > 0 || Associations is not null)
        {
            _ = LoadAssociationsAsync(api, ++_associationRequest);
        }
    }

    private IEnumerable<(string Device, string Connector)> ReportingConnectors(DateTimeOffset now) =>
        _currentSince.Where(pair => now - pair.Value >= TimeSpan.FromSeconds(3)).Select(pair => pair.Key);

    internal Task RefreshAssociationStatusAsync(IMonitoringApi api) => LoadAssociationsAsync(api, ++_associationRequest);

    private async Task LoadAssociationsAsync(IMonitoringApi api, int request)
    {
        try
        {
            var overview = await api.GetAssociationsAsync(StopToken);
            if (request == _associationRequest && ReferenceEquals(api, Api))
            {
                UseAssociations(api, overview);
            }
        }
        catch (Exception error) when (error is HttpRequestException or MonitoringApiException or IOException or JsonException
                                      or NotSupportedException or OperationCanceledException or ArgumentException)
        {
            if (request == _associationRequest && ReferenceEquals(api, Api) && !StopToken.IsCancellationRequested)
            {
                _topology = null;
                _nextInventoryCheck = DateTimeOffset.UtcNow.AddSeconds(15);
            }
        }
    }

    internal void UseAssociations(IMonitoringApi api, AssociationOverview overview)
    {
        if (!ReferenceEquals(api, Api))
        {
            return;
        }

        _associationRequest++;

        AutomaticSources = ConnectionMatcher.AutomaticSources(overview, IdentificationSnapshot, DateTimeOffset.UtcNow);

        Dashboard.FindWireViewGpu = address =>
        {
            if (AssociatedGpu(WireViewIdentity.Id, address) is { } gpu)
            {
                return (gpu.DeviceId, overview.GpuName(gpu));
            }

#if TELEMETRY_DEBUG
            if (api is Debugging.Api.DebugMonitoringApi simulation)
            {
                return simulation.AttachedGpu(address);
            }
#endif
            return null;
        };

        Associations = overview;
        SynchronizeSelection();

        Recorder.SetDevices(overview, AutomaticSources);

        var devices = overview.Inventory.Devices;
        var gpus = devices.Where(item => item.PluginId == NvidiaIdentity.Id).ToArray();
        var settings = overview.Settings;
        var connectors = ReportingConnectors(DateTimeOffset.UtcNow).ToHashSet();
        var reporting = IdentificationSnapshot?.AllSensors().Select(item => (item.Identity.PluginId, item.Identity.DeviceId)).ToHashSet();
        var review = false;

        foreach (var device in devices.Where(item => item.PluginId is WireViewIdentity.Id or MsiIdentity.Id))
        {
            if (reporting?.Contains((device.PluginId, device.DeviceId)) != true)
            {
                continue;
            }

            foreach (var connector in device.Connectors.Length == 0 ? new string?[] { null } : device.Connectors)
            {
                if (connector is not null && !connectors.Contains((device.DeviceId, connector)))
                {
                    continue;
                }

                var link = settings.Links.FirstOrDefault(item => item.Source.PluginId == device.PluginId
                                                                 && item.Source.HardwareId == device.HardwareId && item.Source.ConnectorId == connector);

                review |= link is null
                    ? gpus.Length > 1 || device.PreviousHardwareId is not null
                    : connector is not null && link.Method == "Unused";
            }
        }

        var missing = settings.Links.Any(link => link.GpuId is not null && gpus.All(gpu => gpu.HardwareId != link.GpuId));
        var pending = overview.Displays.Any(item => item.Error is not null || item.ExpiresAt <= DateTimeOffset.UtcNow);

        _requiresRestoration = pending;

        OnPropertyChanged(nameof(CanDismissAssociations));

        AssociationPrompt = pending ? "A WireView display still needs to be restored."
            : missing ? "An associated GPU is unavailable. Review its connections."
            : "Match your WireViews and power supply connectors to their graphics cards.";

        ShowAssociationPrompt = pending || ((missing || review) && _topology != _dismissedTopology);

        Dashboard.FindMsiGpu = (address, connector) => AssociatedGpu(MsiIdentity.Id, address, connector)?.DeviceId;

        RefreshPresentation(force: true);
    }
}
