using System.Text.Json;
using RTXLens.Client.Http;
using RTXLens.Contracts.Discovery;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;

namespace RTXLens.App.ViewModels.Shell;

internal sealed partial class ShellViewModel
{
    private readonly Dictionary<string, DisplayDevice> _liveDisplays = [];
    private readonly Dictionary<string, DisplayDevice> _virtualDisplays = [];

    private Dictionary<string, DisplayDevice> Displays => IsSimulation ? _virtualDisplays : _liveDisplays;
    private PinComparison?[]? _virtualComparisons;
    internal PinComparison?[] PinComparisons => (IsSimulation ? _virtualComparisons : Preferences.PinComparisons) ?? [];
    private WidgetDevices? _sentDevices;
    private bool _sendingDevices;
    private DateTimeOffset _retryDevices;

    internal HardwareDevice? Device(string plugin, string address) =>
        Associations?.Inventory.Devices.FirstOrDefault(item =>
            item.PluginId == (plugin == AsusIdentity.Id ? NvidiaIdentity.Id : plugin) && item.DeviceId == address);

    internal string DeviceName(string plugin, string address)
    {
        var device = Device(plugin, address);
        if (device is null || Associations is not { } overview)
        {
            return address;
        }

        var peers = overview.Inventory.Devices.Where(item => item.PluginId == device.PluginId).ToArray();
        var index = Array.IndexOf(peers, device) + 1;

        if (device.PluginId == NvidiaIdentity.Id)
        {
            var name = overview.GpuName(device);
            if (name == device.Name && name.StartsWith("Virtual GPU ", StringComparison.Ordinal))
            {
                name = name.Split(" · ").Last();
            }

            return peers.Length > 1 ? $"GPU {index} · {name}" : name;
        }

        var label = peers.Length == 1 ? device.Name : plugin == MsiIdentity.Id ? $"PSU {index} · {device.Name}" : $"WireView {index}";

        return plugin == WireViewIdentity.Id && Dashboard.FindWireViewGpu?.Invoke(address) is { } gpu
            ? $"{label} · {gpu.Name}" : label;
    }

    private void SelectDisplay(HardwarePanelViewModel panel, string address, string? connector)
    {
        _selectionSource = panel.Id;

        Choose(panel.Id, address, connector);
        SynchronizeSelection();

        if (!IsSimulation && Preferences.RememberDevices)
        {
            Preferences = Preferences with { DisplayDevices = CurrentDisplays() };
            _ = SaveDisplayPreferencesAsync();
        }
    }

    private string? _selectionSource;

    private void SynchronizeSelection()
    {
        if (!Preferences.SynchronizeDevices)
        {
            return;
        }

        var panel = Dashboard.Panels.FirstOrDefault(item => item.Id == _selectionSource) ?? Dashboard.SelectedPanel;
        if (panel is null)
        {
            return;
        }

        var choice = Displays.GetValueOrDefault(panel.Id);
        var address = choice is null ? panel.DisplayedDeviceId : DisplayAddress(choice);

        if (address is null)
        {
            return;
        }

        var connector = choice?.Connector ?? (panel.IsMsi ? panel.Msi.SingleActiveConnector : null);

        var gpu = panel.IsWireView
            ? Dashboard.FindWireViewGpu?.Invoke(address)?.Id
            : panel.IsMsi ? AssociatedGpu(panel.Id, address, connector)?.DeviceId : address;

        if (gpu is not null)
        {
            foreach (var other in Dashboard.Panels.Where(item => item != panel))
            {
                if ((other.IsNvidia || other.IsAsus) && other.DeviceIds.Contains(gpu))
                {
                    Choose(other.Id, gpu, null);
                }
                else if (other.IsWireView && other.DeviceIds.Where(id => Dashboard.FindWireViewGpu?.Invoke(id)?.Id == gpu).ToArray() is [var meter])
                {
                    Choose(other.Id, meter, null);
                }
                else if (other.IsMsi && Outputs(gpu).ToArray() is [var output])
                {
                    Choose(other.Id, output.Psu, output.Connector);
                }
            }
        }
    }

    private void Choose(string plugin, string id, string? port)
    {
        Displays[plugin] = new(plugin, id, Device(plugin, id)?.HardwareId, port);
        Dashboard.SetDisplay(plugin, id, port);
    }

    private IEnumerable<(string Psu, string Connector)> Outputs(string gpu)
    {
        if (Associations is null)
        {
            yield break;
        }

        foreach (var psu in Associations.Inventory.Devices.Where(item => item.PluginId == MsiIdentity.Id))
        {
            foreach (var port in psu.Connectors)
            {
                if (AssociatedGpu(psu.PluginId, psu.DeviceId, port)?.DeviceId == gpu)
                {
                    yield return (psu.DeviceId, port);
                }
            }
        }
    }

    private string? DisplayAddress(DisplayDevice choice)
    {
        if (choice.HardwareId is null)
        {
            return choice.Address;
        }

        var plugin = choice.Plugin == AsusIdentity.Id ? NvidiaIdentity.Id : choice.Plugin;
        return Associations?.Inventory.Devices.FirstOrDefault(item => item.PluginId == plugin && item.HardwareId == choice.HardwareId)?.DeviceId;
    }

    internal DisplayDevice[] CurrentDisplays() => [.. _liveDisplays.Values];

    private void RestoreDisplays()
    {
        foreach (var panel in Dashboard.Panels)
        {
            var saved = Displays.GetValueOrDefault(panel.Id);
            var id = saved is null ? null : DisplayAddress(saved);

            Dashboard.SetDisplay(panel.Id, id, id is null ? null : saved?.Connector);
        }
    }

    internal void RememberTab(string? tab)
    {
        if (!IsSimulation && Preferences.RememberLastTab && tab is not null && Preferences.LastTab != tab)
        {
            Preferences = Preferences with { LastTab = tab };
            _ = SaveDisplayPreferencesAsync();
        }
    }

    private async Task SaveDisplayPreferencesAsync()
    {
        try
        {
            await PersistPreferencesAsync(Preferences);
        }
        catch (OperationCanceledException) when (StopToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            OperationStatus = error.Message;
        }
    }

    private WidgetDevices WidgetSelection()
    {
        if (!Preferences.FollowDesktopDevices)
        {
            return new(null, null, null, null, null);
        }

        var astral = Comparison(AsusIdentity.Id);
        var wire = Comparison(WireViewIdentity.Id);

        return new(Selected(NvidiaIdentity.Id), Selected(AsusIdentity.Id), Selected(WireViewIdentity.Id), Selected(MsiIdentity.Id),
            _liveDisplays.GetValueOrDefault(MsiIdentity.Id)?.Connector)
        {
            AstralPsu = astral?.Psu,
            AstralConnector = astral?.Connector.ToString(),
            WireViewPsu = wire?.Psu,
            WireViewConnector = wire?.Connector.ToString()
        };

        (string Psu, int Connector)? Comparison(string plugin) =>
            Dashboard.Panels.FirstOrDefault(dashboardPanel => dashboardPanel.Id == plugin) is { } panel
                ? ComparisonFor(panel)
                : null;

        string? Selected(string plugin) => _liveDisplays.TryGetValue(plugin, out var saved)
            ? DisplayAddress(saved) ?? "unavailable"
            : Dashboard.Panels.FirstOrDefault(panel => panel.Id == plugin)?.DisplayedDeviceId;
    }

    private async Task PublishDisplaysAsync(DateTimeOffset now)
    {
        if (IsSimulation || _sendingDevices || now < _retryDevices || !_connected)
        {
            return;
        }

        var devices = WidgetSelection();
        if (devices == _sentDevices)
        {
            return;
        }

        _sendingDevices = true;

        var api = _liveApi;
        try
        {
            await api.SetWidgetDevicesAsync(devices, StopToken);

            if (ReferenceEquals(api, _liveApi))
            {
                _sentDevices = devices;
            }
        }
        catch (Exception error) when (error is HttpRequestException or MonitoringApiException or JsonException or IOException or OperationCanceledException)
        {
            _retryDevices = now.AddSeconds(15);
        }
        finally
        {
            _sendingDevices = false;
        }
    }

    internal string DeviceKey(string plugin, string id) => Device(plugin, id)?.HardwareId ?? id;

    internal async Task SetComparisonAsync(string plugin, string source, PinComparison? selection)
    {
        var overrides = PinComparisons.Where(item => item is not null && (item.Plugin != plugin || item.Source != source)).ToList();
        if (selection is not null)
        {
            overrides.Add(selection);
        }

        if (IsSimulation)
        {
            _virtualComparisons = [.. overrides];
            RefreshPresentation(force: true);
        }
        else
        {
            await ChangePreferencesAsync(current => current with { PinComparisons = [.. overrides] });
        }
    }

    private (string Psu, int Connector)? ComparisonFor(HardwarePanelViewModel panel)
    {
        if (panel.DisplayedDeviceId is not { } id)
        {
            return null;
        }

        var psus = Dashboard.Panels.FirstOrDefault(item => item.IsMsi)?.DeviceIds ?? [];
        var manual = PinComparisons.FirstOrDefault(item => item is not null && item.Plugin == panel.Id && item.Source == DeviceKey(panel.Id, id));

        if (manual is not null)
        {
            var psu = psus.FirstOrDefault(item => DeviceKey(MsiIdentity.Id, item) == manual.Psu);
            return psu is null ? null : (psu, manual.Connector == "2" ? 2 : 1);
        }

        var gpu = panel.IsAsus ? id : Dashboard.FindWireViewGpu?.Invoke(id)?.Id;
        if (gpu is not null && Outputs(gpu).ToArray() is [var output])
        {
            return (output.Psu, output.Connector == "2" ? 2 : 1);
        }

        if (Associations is null && psus is [var only] && panel.DeviceIds.Length == 1
            && !Dashboard.Panels.Any(item => item is { IsNvidia: true, DeviceIds.Length: > 1 }))
        {
            return (only, panel.IsAsus ? Preferences.AsusPsuConnector : Preferences.WireViewPsuConnector);
        }

        return null;
    }
}
