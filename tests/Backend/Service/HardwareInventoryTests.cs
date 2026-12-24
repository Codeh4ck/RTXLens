using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RTXLens.Contracts.Discovery;
using RTXLens.Hardware.Nvidia;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Plugins.GenericNvidia;
using RTXLens.Plugins.Msi.Device;
using RTXLens.Service;
using RTXLens.Service.Configuration;
using RTXLens.Service.Services;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.TestDoubles;

namespace RTXLens.Tests.Service;

internal static class HardwareInventoryTests
{
    public static async Task RunAsync(TestRunner runner)
    {
        runner.Run(RejectsUnusableIdentifiers);
        runner.Run(AssociationsFollowHardware);
        await runner.RunAsync(AssociationEndpointsAreLocalAsync);
        await runner.RunAsync(RestoresDisplayAfterRestartAsync);
        await runner.RunAsync(IdentifiesGpusAndDetectsReplacementsAsync);
        await runner.RunAsync(RestrictsInventoryToLocalDesktopAsync);
        await runner.RunAsync(ServesCachedGpuTelemetryAsync);
    }

    private static void AssociationsFollowHardware()
    {
        var gpu = new HardwareDevice("generic-nvidia", "pci1", "RTX 5090", "uuid", []);
        var meter = new HardwareDevice("wireview-pro2", "com1", "WireView", "uid", []);
        var psu = new HardwareDevice("msi-psu", "hid", "PSU", "serial", []) { Connectors = ["1", "2"] };
        var inventory = new HardwareInventory(Guid.NewGuid(), "PC", [gpu, meter, psu], []);
        var settings = HardwareAssociations.Empty(inventory.MachineId);
        var wire = new HardwareLink(new(meter.PluginId, "uid", null), "uuid", "Manual", default);
        var connector = new HardwareLink(new(psu.PluginId, "serial", "2"), "uuid", "Manual", default);
        var now = DateTimeOffset.UtcNow;
        var saved = settings.ValidateChanges(inventory, settings with { Links = [wire, connector] }, now);
        var moved = new AssociationOverview(inventory with
        {
            Devices = [gpu with { DeviceId = "pci3" }, meter with { DeviceId = "com5" }, psu]
        }, saved, []);
        TestAssert.Equal("pci3", moved.Resolve("wireview-pro2", "COM5")?.DeviceId);
        TestAssert.Equal("pci3", moved.Resolve("msi-psu", "hid", "2")?.DeviceId);
        TestAssert.Equal(null, moved.Resolve("msi-psu", "hid", "1"));
        var replaced = moved with { Inventory = inventory with { Devices = [gpu with { HardwareId = "new" }, meter] } };
        TestAssert.Equal(null, replaced.Resolve("wireview-pro2", "com1"));
        TestAssert.Throws<ArgumentException>(() => settings.ValidateChanges(inventory, settings with { Links = [wire, wire] }, now));
        TestAssert.Throws<ArgumentException>(() => settings.ValidateChanges(inventory, settings with { Links = [wire with { GpuId = "missing" }] }, now));
        TestAssert.Throws<ArgumentException>(() => settings.ValidateChanges(inventory, settings with
        {
            Links = [connector with { Source = connector.Source with { ConnectorId = "3" } }]
        }, now));
    }

    private static async Task AssociationEndpointsAreLocalAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        const string url = "/hardware/associations";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Origin", "https://example.com");
        using var denied = await host.Client.SendAsync(request);
        TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var json = AppJsonContext.Default;
        const string widget = "/hardware/widget-devices";
        var devices = new WidgetDevices("gpu-2", "gpu-2", null, "msi", "2");
        using var browser = new HttpRequestMessage(HttpMethod.Put, widget) { Content = JsonContent.Create(devices, json.WidgetDevices) };
        browser.Headers.Add("Origin", "https://example.com");
        using var blocked = await host.Client.SendAsync(browser);
        TestAssert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        using var invalid = await host.Client.PutAsJsonAsync(widget, devices with { Connector = "3" }, json.WidgetDevices);
        TestAssert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var selected = await host.Client.PutAsJsonAsync(widget, devices, json.WidgetDevices);
        TestAssert.Equal(HttpStatusCode.NoContent, selected.StatusCode);

        var snapshot = await host.Client.GetFromJsonAsync(url, json.AssociationOverview);
        var original = snapshot!.Settings;
        using var saved = await host.Client.PutAsJsonAsync(url, original, json.HardwareAssociations);
        TestAssert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var stale = await host.Client.PutAsJsonAsync(url, original, json.HardwareAssociations);
        TestAssert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        TestAssert.Equal(1L, (await host.Client.GetFromJsonAsync(url, json.AssociationOverview))!.Settings.Revision);
    }

    private static async Task RestoresDisplayAfterRestartAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        var state = new WireViewTestState();
        var original = state.Configuration.Display! with { BackgroundColor = 0xff110011, BackgroundBitmapId = 1 };
        state.Configuration = state.Configuration with { Display = original };
        using var reader = new TestWireViewReader(state);
        var request = new DisplayRequest("test-meter", 1);
        using var first = Service();
        TestAssert.Throws<ArgumentException>(() => first.Change(reader, request, false));
        state.Sample = state.Sample with { FaultStatus = 0 };
        TestAssert.Throws<ArgumentException>(() => first.Change(reader, request with { HardwareId = "replacement" }, false));
        first.Change(reader, request, false);
        TestAssert.True(original.BackgroundColor != state.Configuration.Display!.BackgroundColor, "The selected meter must change color.");
        TestAssert.Throws<ArgumentException>(() => first.CheckSettingsAccess(reader));
        using var restarted = Service();
        TestAssert.Equal(1, restarted.Status.Length);
        var highlighted = state.Configuration;
        state.Configuration = highlighted with { Display = highlighted.Display! with { BackgroundColor = 0xff222222 } };
        TestAssert.Throws<ArgumentException>(() => restarted.Change(reader, request, true));
        TestAssert.Equal(1, restarted.Status.Length);
        state.Configuration = highlighted;
        state.Configuration = state.Configuration with { FanDutyMin = 48, Display = state.Configuration.Display with { TimeoutS = 42 } };
        restarted.Change(reader, request, true);
        TestAssert.Equal(original with { TimeoutS = 42 }, state.Configuration.Display);
        TestAssert.Equal((byte)48, state.Configuration.FanDutyMin);
        TestAssert.Equal(0, restarted.Status.Length);
        restarted.Change(reader, request with { Rotate = true }, false);
        TestAssert.Equal((byte)1, state.Configuration.Display!.Rotation);
        restarted.Change(reader, request, true);
        TestAssert.Equal(original.Rotation, state.Configuration.Display!.Rotation);
        return;

        WireViewIdentificationService Service() => new(NullLogger<WireViewIdentificationService>.Instance, TimeProvider.System,
            null!, null!, new RuntimeConfigurationFile(host.ConfigurationPath));
    }

    private static void RejectsUnusableIdentifiers()
    {
        const string uuid = "GPU-12345678-9abc-4def-8123-456789abcdef";
        TestAssert.Equal(uuid, NvidiaDiagnosticsReader.ParseUuid(Encoding.ASCII.GetBytes(uuid + '\0')));
        TestAssert.Equal(null, NvidiaDiagnosticsReader.ParseUuid(Encoding.ASCII.GetBytes(uuid)));
        TestAssert.Equal(null, NvidiaDiagnosticsReader.ParseUuid("GPU-00000000-0000-0000-0000-000000000000\0"u8));
        TestAssert.Equal(null, MsiPsuReader.HardwareId(1, "0000"));
        TestAssert.True(MsiPsuReader.HardwareId(1, "ABC") != MsiPsuReader.HardwareId(1, "DEF"), "Distinct PSU serials must remain distinct.");
    }

    private static async Task IdentifiesGpusAndDetectsReplacementsAsync()
    {
        const string first = "nvidia-pci/01/00/2b8510de/89e31043";
        const string second = "nvidia-pci/02/00/2b8510de/89e31043";
        var source = new TestNvidiaHardwareSource
        {
            Devices = [new(first, "/gpu-nvidia/0", "RTX 5090") { SubsystemId = 0x89e31043 }, new(second, "/gpu-nvidia/1", "RTX 5090")],
            Uuids = { [first] = "gpu-a", [second] = "gpu-b" }
        };

        using var reader = new NvidiaTelemetryReader(source, TimeProvider.System);
        var factory = new GenericNvidiaPluginFactory(reader);
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();

        var initial = Scan();
        TestAssert.True(initial.MachineId != Guid.Empty, "The installation needs an identity.");
        TestAssert.Equal(2, initial.Devices.Length);
        TestAssert.Equal("gpu-a", initial.Devices[0].HardwareId);
        TestAssert.Equal("asus-astral", initial.Devices[0].AdditionalPlugins.Single());
        TestAssert.Equal("gpu-b", initial.Devices[1].HardwareId);
        TestAssert.Equal(second, initial.Devices[1].DeviceId);

        source.Uuids.Clear();
        TestAssert.True(Scan().Devices.All(device => device.HardwareId is null), "PCI fallback must not claim physical identity.");
        source.Uuids[first] = source.Uuids[second] = "duplicate";
        TestAssert.True(Scan().Devices.All(device => device.HardwareId is null), "Duplicate serials are ambiguous.");
        source.Uuids[first] = "replacement";
        source.Uuids[second] = "gpu-b";
        var changed = Scan();
        TestAssert.Equal(initial.MachineId, changed.MachineId);
        TestAssert.Equal("gpu-a", changed.Devices[0].PreviousHardwareId);
        TestAssert.Equal(null, changed.Devices[1].PreviousHardwareId);
        TestAssert.Equal(0, source.Reads);
        TestAssert.Equal(0, source.PinReads);
        return;

        HardwareInventory Scan() => new HardwareInventoryService(NullLogger<HardwareInventoryService>.Instance, new RuntimeConfigurationFile(host.ConfigurationPath), [factory])
            .Discover(CancellationToken.None);
    }

    private static async Task ServesCachedGpuTelemetryAsync()
    {
        var source = new TestNvidiaHardwareSource
        {
            Devices = [new("pci-a", "0", "RTX 5090"), new("pci-b", "1", "RTX 5090")],
            Sensors = [new("GPU Board", SensorType.Power, 0, 320)],
            Uuids = { ["pci-a"] = "duplicate", ["pci-b"] = "duplicate" }
        };
        await using var host = await MonitoringTestHost.StartWithWireViewAsync(new WireViewTestState(), profileGpu: source);
        host.GpuReader.ReadGpus(new() { PollingMode = Plugins.GenericNvidia.Contracts.Configuration.GpuPollingMode.All },
            TimeSpan.FromSeconds(5), null, CancellationToken.None, out _);
        var readings = await host.Client.GetFromJsonAsync("/hardware/gpus", AppJsonContext.Default.GpuTelemetryArray);
        TestAssert.Equal(2, readings!.Length);
        TestAssert.Equal("pci-a", readings.Single(gpu => gpu.Primary).DeviceId);
        TestAssert.True(readings.All(gpu => gpu.BoardWatts == 320 && gpu.HardwareId is null), "Duplicate identifiers cannot identify a card.");
        TestAssert.Equal(2, source.Reads);
        const string url = "/hardware/identification/session";
        var json = AppJsonContext.Default;
        using var started = await host.Client.PostAsJsonAsync(url, new IdentificationRequest(null), json.IdentificationRequest);
        started.EnsureSuccessStatusCode();
        var session = (await started.Content.ReadFromJsonAsync(json.IdentificationFrame))!.Session;
        using var stopped = await host.Client.PostAsJsonAsync(url, new IdentificationRequest(session, true), json.IdentificationRequest);
        stopped.EnsureSuccessStatusCode();
    }

    private static async Task RestrictsInventoryToLocalDesktopAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/hardware/inventory");
        request.Headers.Add("Origin", "https://example.com");
        using var denied = await host.Client.SendAsync(request);
        TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var telemetry = new HttpRequestMessage(HttpMethod.Get, "/hardware/gpus");
        telemetry.Headers.Add("Origin", "https://example.com");
        using var forbidden = await host.Client.SendAsync(telemetry);
        TestAssert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        TestAssert.Equal("[]", await host.Client.GetStringAsync("/hardware/gpus"));

        var inventory = await host.Client.GetFromJsonAsync("/hardware/inventory", AppJsonContext.Default.HardwareInventory);
        TestAssert.Equal(Environment.MachineName, inventory!.MachineName);
        TestAssert.Equal(0, inventory.Devices.Length);
    }
}