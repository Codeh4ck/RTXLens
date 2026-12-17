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
        await runner.RunAsync(IdentifiesGpusAndDetectsReplacementsAsync);
        await runner.RunAsync(RestrictsInventoryToLocalDesktopAsync);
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
        HardwareInventory Scan() => new HardwareInventoryService(NullLogger<HardwareInventoryService>.Instance, new RuntimeConfigurationFile(host.ConfigurationPath), [factory])
            .Discover(CancellationToken.None);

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
    }

    private static async Task RestrictsInventoryToLocalDesktopAsync()
    {
        await using var host = await MonitoringTestHost.StartWithoutPluginsAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/hardware/inventory");
        request.Headers.Add("Origin", "https://example.com");
        using var denied = await host.Client.SendAsync(request);
        TestAssert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var inventory = await host.Client.GetFromJsonAsync("/hardware/inventory", AppJsonContext.Default.HardwareInventory);
        TestAssert.Equal(Environment.MachineName, inventory!.MachineName);
        TestAssert.Equal(0, inventory.Devices.Length);
    }
}