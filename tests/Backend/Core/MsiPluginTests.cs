using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Plugins.Msi;
using RTXLens.Plugins.Msi.Configuration;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.Msi.Device;
using RTXLens.Plugins.Msi.Protocol;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.TestDoubles;

namespace RTXLens.Tests.Core;

internal static class MsiPluginTests
{
    public static async Task RunAsync(TestRunner runner)
    {
        runner.Run(DecodesCapturedPinData);
        await runner.RunAsync(MonitorsAllPsusWithoutCopyingFanSettingsAsync);
        runner.Run(ReadsLengthPrefixedPsuSerial);
        runner.Run(RejectsUnusablePsuSerials);
        runner.Run(CachesPsuIdentityOnlyWhileConnected);
        runner.Run(HandlesUnavailablePsuIdentity);
        runner.Run(RejectsForeignBusyAndTruncatedReports);
        runner.Run(LimitsWritesToVerifiedFanCommands);
        runner.Run(ValidatesOptions);
        runner.Run(RecognizesBothTsModelsAndRejectsOtherDevices);
        await runner.RunAsync(PreservesConnectorIdentityAndDropsDisconnectedReadingsAsync);
    }

    private static async Task MonitorsAllPsusWithoutCopyingFanSettingsAsync()
    {
        var primary = new MsiTestState();
        var secondary = new List<MsiTestState>();
        var settings = MsiSettings.WithOptions(new(), new MsiOptions("psu-b", MsiFanControl.Manual, 60));
        using var plugin = new MsiPlugin(settings, TimeProvider.System, new TestMsiReader(primary, ["psu-a", "psu-b", "psu-c"]),
            createReader: () =>
            {
                var state = new MsiTestState();
                secondary.Add(state);
                return new TestMsiReader(state);
            });

        var sample = await plugin.PollAsync(CancellationToken.None);
        TestAssert.Equal("psu-b", sample.Sensors.First().Identity.DeviceId);
        TestAssert.Equal(MsiFanControl.Manual, primary.LastOptions!.FanControl);
        TestAssert.True(sample.AdditionalSensors.Select(item => item.Identity.DeviceId).ToHashSet().SetEquals(["psu-a", "psu-c"]),
            "Both secondary devices should report.");
        TestAssert.True(secondary.All(item => item.LastOptions?.FanControl == MsiFanControl.Unmanaged), "Secondary fans must stay unmanaged.");
    }

    private static void DecodesCapturedPinData()
    {
        var raw = Convert.FromHexString("0051E05FF0A9E029E00FE00EE00FE00EE00FE00EE000E000E000E000E000E000E0");
        var reply = MsiProtocol.MatchReply(MsiProtocol.ReadRequest(0xE0), raw, 30)!;
        var currents = MsiProtocol.Currents(reply);
        TestAssert.Equal(0.9375, currents[0][0]);
        TestAssert.Equal(0.875, currents[0][1]);
        TestAssert.True(currents[1].All(value => value == 0), "Unused connector currents must remain zero.");
    }

    private static void ReadsLengthPrefixedPsuSerial()
    {
        const int product = MsiPsuModels.Ai1300TsProductId;
        var requests = new List<string>();

        TestAssert.Equal("12345678-99999", MsiPsuIdentity.ReadSerial(product, false, Exchange));
        TestAssert.Equal("00FA51,005111,005113", string.Join(",", requests));
        requests.Clear();
        TestAssert.Equal("12345678-99999", MsiPsuIdentity.ReadSerial(product, true, Exchange));
        TestAssert.Equal("005113", requests.Single());
        requests.Clear();
        TestAssert.Equal(null, MsiPsuIdentity.ReadSerial(MsiPsuModels.Ai1600TsProductId, false, Exchange));
        TestAssert.Equal("00FA51,005111", string.Join(",", requests));
        return;

        byte[] Exchange(byte[] packet, int length)
        {
            TestAssert.Equal(65, packet.Length);
            TestAssert.True(packet.AsSpan(3).IndexOfAnyExcept((byte)0) < 0, "Identity requests carry no parameters.");
            var header = Convert.ToHexString(packet.AsSpan(0, 3));
            requests.Add(header);
            byte[] raw = header switch
            {
                "00FA51" => [0xFA, 0x51, 1],
                "005111" => [0x51, 0x11, .. "MPG Ai1300TS"u8],
                "005113" => [0, 0x51, 0x13, 14, .. "12345678-99999"u8],
                _ => throw new InvalidOperationException("Unexpected identity request.")
            };
            return MsiProtocol.MatchReply(packet, raw, length)!;
        }
    }

    private static void RejectsUnusablePsuSerials()
    {
        TestAssert.Equal(null, MsiProtocol.Serial([]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x12, 4, .. "AB12"u8]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x13, 0]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x13, 14, .. "AB12"u8]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x13, 4, .. "0000"u8]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x13, 4, 65, 66, 0, 0xFF]));
        TestAssert.Equal(null, MsiProtocol.Serial([0, 0x51, 0x13, 4, .. "ABCDE"u8]));
    }

    private static void CachesPsuIdentityOnlyWhileConnected()
    {
        const int product = MsiPsuModels.Ai1300TsProductId;
        var identity = new MsiPsuIdentity();
        identity.Connected("one");
        var first = identity.Identify("one", product, () => "0000", active => active ? "12345678-99999" : null, CancellationToken.None);
        TestAssert.Equal(MsiPsuReader.HardwareId(product, "12345678-99999"), first);
        TestAssert.True(first!.StartsWith("msi/aa6f/") && !first.Contains("12345678-99999"), "Only the hash should leave inventory.");
        TestAssert.Equal(first, identity.Identify("one", product, () => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), CancellationToken.None));
        TestAssert.Equal(MsiPsuReader.HardwareId(product, "second"),
            identity.Identify("two", product, () => null, active => active ? null : "second", CancellationToken.None));

        identity.Disconnected();
        identity.Connected("one");
        TestAssert.Equal(MsiPsuReader.HardwareId(product, "replacement"),
            identity.Identify("one", product, () => "replacement", _ => throw new InvalidOperationException(), CancellationToken.None));
    }

    private static void HandlesUnavailablePsuIdentity()
    {
        var identity = new MsiPsuIdentity();
        const int product = MsiPsuModels.Ai1300TsProductId;
        identity.Connected("one");
        TestAssert.Equal(null, identity.Identify("one", product, () => throw new IOException(), _ => throw new TimeoutException(), CancellationToken.None));
        TestAssert.Equal(null, identity.Identify("one", product, () => null, _ => throw new System.ComponentModel.Win32Exception(5), CancellationToken.None));
        TestAssert.Throws<OperationCanceledException>(() =>
            identity.Identify("one", product, () => null, _ => throw new OperationCanceledException(), CancellationToken.None));
        TestAssert.Equal(null, identity.Identify("one", product, () => null, _ =>
        {
            identity.Disconnected();
            return "previous";
        }, CancellationToken.None));
        TestAssert.Equal(MsiPsuReader.HardwareId(product, "recovered"),
            identity.Identify("one", product, () => throw new NotSupportedException(), _ => "recovered", CancellationToken.None));
    }

    private static void RejectsForeignBusyAndTruncatedReports()
    {
        var request = MsiProtocol.ReadRequest(0xE0);
        TestAssert.True(MsiProtocol.MatchReply(request, [0x51, 0x40, 0, 0], 2) is null, "Foreign report must be ignored.");
        TestAssert.Throws<IOException>(() => MsiProtocol.MatchReply(request, [0x51, 0xE0, 1], 30));
        TestAssert.Throws<IOException>(() => MsiProtocol.MatchReply(request, [0x51, 0xE0, 0xFE, 0], 2));
        TestAssert.True(MsiProtocol.MatchReply(request, [0x51, 0xE0, 0xFE, 1], 2) is not null, "Valid FE data is not a busy response.");
    }

    private static void LimitsWritesToVerifiedFanCommands()
    {
        TestAssert.Equal("005041030032", Convert.ToHexString(MsiProtocol.FanRequest(false, 50).AsSpan(0, 6)));
        TestAssert.Equal("005041010000", Convert.ToHexString(MsiProtocol.FanRequest(true, 99).AsSpan(0, 6)));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => MsiProtocol.FanRequest(false, 101));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => MsiProtocol.ReadRequest(0xC0));
    }

    private static void ValidatesOptions()
    {
        TestAssert.Equal(MsiFanControl.Unmanaged, MsiSettings.GetOptions(new PluginSettings()).FanControl);
        TestAssert.Throws<ArgumentException>(() => MsiSettings.GetOptions(new PluginSettings { PollIntervalMs = 500 }));
        TestAssert.Throws<ArgumentException>(() => new MsiOptions { FanDutyPercent = -1 }.Validate());
        TestAssert.Throws<ArgumentException>(() => new MsiOptions { FanControl = (MsiFanControl)9 }.Validate());
    }

    private static void RecognizesBothTsModelsAndRejectsOtherDevices()
    {
        TestAssert.Equal("MPG Ai1300TS", MsiPsuModels.Name(0x0DB0, 0xAA6F));
        TestAssert.Equal("MPG Ai1600TS", MsiPsuModels.Name(0x0DB0, 0x808C));
        TestAssert.True(MsiPsuModels.Matches(0x808C, "MPG Ai1600TS"), "Ai1600TS must pass model verification.");
        TestAssert.False(MsiPsuModels.Matches(0xAA6F, "MPG Ai1600TS"), "Model and USB identity must agree.");
        TestAssert.False(MsiPsuModels.Matches(0x808C, "MEG Ai1600T"), "Other MSI families must remain excluded.");
        TestAssert.Equal<string?>(null, MsiPsuModels.Name(0xFFFF, 0x808C));
        TestAssert.Equal<string?>(null, MsiPsuModels.Name(0x0DB0, 0xFFFF));
    }

    private static async Task PreservesConnectorIdentityAndDropsDisconnectedReadingsAsync()
    {
        var state = new MsiTestState();
        using var plugin = new MsiPlugin(new PluginSettings(), TimeProvider.System, new TestMsiReader(state));
        var sample = await plugin.PollAsync(CancellationToken.None);
        TestAssert.Equal(18, sample.Sensors.Length);
        TestAssert.Equal(18, sample.Sensors.Select(sensor => sensor.Identity.Key).Distinct().Count());
        TestAssert.Equal(12, sample.Sensors.Count(sensor => sensor.Identity.Component == SensorComponent.PsuPin));
        TestAssert.False(sample.Sensors.Any(sensor => sensor.Identity.Metric is SensorMetric.Power or SensorMetric.Voltage or SensorMetric.FaultStatus),
            "Unverified measurements must never be fabricated.");
        plugin.ApplySettings(MsiSettings.WithOptions(new PluginSettings(), new MsiOptions { FanControl = MsiFanControl.Manual, FanDutyPercent = 75 }));
        await plugin.PollAsync(CancellationToken.None);
        TestAssert.Equal(75, state.LastOptions!.FanDutyPercent);
        state.Available = false;
        var missing = await plugin.PollAsync(CancellationToken.None);
        TestAssert.Equal(PluginState.NoDevice, missing.State);
        TestAssert.True(plugin.Latest is null && missing.Sensors.Length == 0, "Disconnect must clear cached values.");
    }
}
