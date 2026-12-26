using Microsoft.Extensions.Logging.Abstractions;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Hardware.Nvidia;
using RTXLens.Tests.TestDoubles;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Warnings;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Service.Configuration;
using RTXLens.Service.Services;
using RTXLens.Tests.Infrastructure;
using RTXLens.Warnings;

namespace RTXLens.Tests.Service;

internal sealed class TestWarningHardware : IWarningHardware
{
    private static readonly Guid Machine = Guid.NewGuid();
    public AssociationOverview Latest { get; set; } = new(new(Machine, "Test", [
        new HardwareDevice("generic-nvidia", "first-gpu", "5090", "uuid-1", []) { AdditionalPlugins = ["asus-astral"] },
        new HardwareDevice("generic-nvidia", "test-gpu", "5090", "uuid-2", []) { AdditionalPlugins = ["asus-astral"] },
        new HardwareDevice("msi-psu", "test-psu", "MSI", "psu", []) { Connectors = ["1", "2"] },
        new HardwareDevice("wireview-pro2", "com2", "WireView", "meter", [])
    ], []), new(Machine, 1, [
        new(new("msi-psu", "psu", "1"), "uuid-1", "Manual", default),
        new(new("msi-psu", "psu", "2"), "uuid-2", "Manual", default),
        new(new("wireview-pro2", "meter", null), "uuid-2", "Manual", default)
    ], []), []);

    public AssociationOverview Read(CancellationToken token) => Latest;
}

internal static class WarningPowerTests
{
    private sealed class Control(string uuid, uint original) : INvidiaPowerControl
    {
        public string HardwareId { get; set; } = uuid;
        public volatile uint Current = original;
        public readonly System.Collections.Concurrent.ConcurrentQueue<uint> Writes = new();
        public (uint Minimum, uint Maximum, uint Requested, uint? Enforced) Read() => (100000, 1000000, Current, Current);
        public void Change(uint expected, uint target)
        {
            TestAssert.Equal(expected, Current);
            Writes.Enqueue(target);
            Current = target;
        }

        public void Dispose() { }
    }

    public static async Task ChangesOnlyReviewedGpuAsync()
    {
        var root = Directory.CreateTempSubdirectory("rtxlens-fleet-power-");
        var first = new Control("uuid-1", 600000);
        var second = new Control("uuid-2", 575000);
        using var reader = new NvidiaTelemetryReader(new TestNvidiaHardwareSource
        {
            Devices = [new("first-gpu", "a", "5090"), new("test-gpu", "b", "5090")]
        }, TimeProvider.System);
        using var discovery = new ProfileGpuDiscovery(TimeProvider.System, NullLogger<ProfileGpuDiscovery>.Instance, reader);
        using var power = new WarningPowerService(new RuntimeConfigurationFile(Path.Combine(root.FullName, "settings.json")),
            discovery, TimeProvider.System, NullLogger<WarningPowerService>.Instance, new TestWarningHardware(),
            id => id == "test-gpu" ? second : first);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        try
        {
            await discovery.StartAsync(token);
            await power.StartAsync(token);
            while (power.RemoteTargets().Length != 2)
            {
                await Task.Delay(50, token);
            }

            var limit = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.LimitPower)
                { Target = "uuid-2", Milliwatts = 300000, ExpectedLimit = 575000 };
            async Task Check(WorkstationCommand command, CommandOutcome expected)
            {
                power.Observe([], [], new("test", 1, true, []));
                var result = await power.ChangeRemotePowerAsync(command, token);
                TestAssert.Equal(expected, result.Outcome);
            }

            await Check(limit with { Target = "uuid-1" }, CommandOutcome.Rejected);
            await Check(limit with { Milliwatts = 90000 }, CommandOutcome.Rejected);
            await Check(limit, CommandOutcome.Completed);
            TestAssert.Equal(300000u, second.Current);
            var restore = new WorkstationCommand(Guid.NewGuid(), WorkstationAction.RestorePower)
                { Target = "uuid-2", Milliwatts = 575000, ExpectedLimit = 300000 };
            await Check(restore with { Milliwatts = 600000 }, CommandOutcome.Rejected);
            await Check(restore, CommandOutcome.Completed);
            TestAssert.Equal(0, first.Writes.Count);
            TestAssert.True(second.Writes.SequenceEqual([300000u, 575000u]), "Unexpected driver writes.");
        }
        finally
        {
            await power.StopAsync(CancellationToken.None);
            await discovery.StopAsync(CancellationToken.None);
            root.Delete(true);
        }
    }

    public static async Task ProtectsOnlyAssociatedCardsAsync()
    {
        var root = Directory.CreateTempSubdirectory("rtxlens-power-");
        var hardware = new TestWarningHardware();
        var first = new Control("uuid-1", 600000);
        var second = new Control("uuid-2", 825125);
        var clock = TimeProvider.System;
        using var discovery = new ProfileGpuDiscovery(clock, NullLogger<ProfileGpuDiscovery>.Instance);
        using var power = new WarningPowerService(new RuntimeConfigurationFile(Path.Combine(root.FullName, "settings.json")),
            discovery, clock, NullLogger<WarningPowerService>.Instance, hardware,
            id => id switch { "first-gpu" => first, "test-gpu" => second, _ => throw new ArgumentException(id) });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var token = timeout.Token;

        var profiles = new[] { Profile("msi-psu", 400000), Profile("wireview-pro2", 300000), Profile("asus-astral", 350000) };
        var inputs = new[] { Source("msi-psu", "test-psu", "1"), Source("msi-psu", "test-psu", "2"),
            Source("wireview-pro2", "com2"), Source("asus-astral", "first-gpu") };

        try
        {
            await power.StartAsync(token);
            await Until(() => second.Current == 400000, 1);
            TestAssert.Equal(0, first.Writes.Count);
            var phone = Guid.NewGuid();
            TestAssert.Equal("unavailable", power.RequestMobilePower(phone, "test", "1", "first-gpu", 200000).State);
            TestAssert.Equal(0, first.Writes.Count);

            await Until(() => second.Current == 300000 && first.Current == 350000, 1, 2, 3);
            await Until(() => first.Current == 600000, 1);
            TestAssert.Equal(300000u, second.Current);
            await Until(() => second.Current == 825125 && power.Held.Length == 0);
            TestAssert.True(second.Writes.SequenceEqual([400000u, 300000u, 825125u]), "Keep the lowest cap until all warnings clear.");

            var overview = hardware.Latest;
            await Until(() => second.Current == 300000, 2);
            hardware.Latest = overview with
            {
                Inventory = overview.Inventory with
                {
                    Devices = [.. overview.Inventory.Devices.Select(device => device.DeviceId == "com2"
                        ? device with { HardwareId = "replacement-meter" } : device)]
                }
            };
            await Until(() => first.Current == 350000, 3);
            await Until(() => first.Current == 600000);
            TestAssert.Equal(300000u, second.Current);
            hardware.Latest = overview;
            await Until(() => second.Current == 825125 && power.Held.Length == 0);

            hardware.Latest = overview with { Settings = overview.Settings with { Links = [] } };
            await Until(() => first.Current == 350000, 2, 3);
            TestAssert.Equal(825125u, second.Current);
            hardware.Latest = overview;
            second.HardwareId = "replacement";
            await Until(() => first.Current == 600000, 1);
            TestAssert.Equal(825125u, second.Current);
        }
        finally
        {
            await power.StopAsync(CancellationToken.None);
            root.Delete(true);
        }

        async Task Until(Func<bool> done, params int[] active)
        {
            do
            {
                var observations = inputs.Select((input, index) => new ConfiguredWarning(new(input.TypeId, input.PluginId, "Overcurrent"),
                    input with { Active = active.Contains(index) }, null)).ToArray();
                var states = active.Select(i => new WarningState(inputs[i].Id, inputs[i].PluginId, inputs[i].DeviceId,
                    inputs[i].TypeId, "Overcurrent", "", WarningPhase.Active, i.ToString(), default, new(), 1, null)
                    { ConnectorId = inputs[i].ConnectorId }).ToArray();
                power.Observe(profiles, observations, new("test", 1, true, states));
                await Task.Delay(50, token);
            } while (!done());
        }

        static DeviceWarningProfile Profile(string plugin, uint limit) => new()
        {
            Id = plugin, Name = plugin, PluginId = plugin, PowerReduction = new(GpuPowerReaction.AssociatedGpu, limit)
        };
        static WarningObservation Source(string plugin, string device, string? connector = null) =>
            new(plugin, device, "overcurrent", true, true, "") { ProfileId = plugin, ConnectorId = connector, IncludeConnectorInId = true };
    }
}
