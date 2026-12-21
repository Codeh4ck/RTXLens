using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RTXLens.Core;
using RTXLens.Plugins.WireView;
using RTXLens.Plugins.WireView.Device;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.Tests.Core;

internal static class WireViewPollingTests
{
    public static void Run(TestRunner runner)
    {
        runner.Run(InventoryUsesHardwareUidAcrossPortChanges);
        runner.Run(PollsThreeSupportedWireViews);
        runner.Run(EditsOnlyTheSelectedWireView);
        runner.Run(PreviewsAndRestoresWithoutStoringOrRetargeting);
        runner.Run(HealthyPollsReadFreshFramesWithoutRediscovery);
        runner.Run(RediscoversAfterUnplugAndRejectsAnUnsupportedReplacement);
        runner.Run(RechecksSamePortIdentityAfterFailedOpen);
        runner.Run(CancelledPollDoesNotDiscoverOrOpenPorts);
        runner.Run(ShortFrameDoesNotPublishPartialReadingsAndNextPollRecovers);
        runner.Run(ReadsBothPhanteksSensorLayouts);
        runner.Run(SupportsPhanteksFaultClearAndKeepsSettingsProOnly);
        runner.Run(RejectsStandardWireViewII);
        runner.Run(RejectsMismatchedWireViewWelcomeAndProduct);
    }

    private static void PollsThreeSupportedWireViews()
    {
        var bus = new FakeBus();
        bus.Plug("COM3");
        bus.Plug("COM4", 0x06).Millivolts = 11900;
        bus.Plug("COM5", 0x08).SensorReply = new byte[96];
        bus.Plug("COM6", 0x07);
        using var plugin = new WireViewPlugin(new(), TimeProvider.System, bus.CreateReader(), new());
        var sample = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal("com3", sample.Sensors.First().Identity.DeviceId);
        TestAssert.True(sample.AdditionalSensors.Select(reading => reading.Identity.DeviceId).ToHashSet().SetEquals(["com4", "com5"]),
            "Only supported secondary devices should contribute readings.");
        TestAssert.Equal(11.9, sample.AdditionalSensors.Single(item => item.Identity is { DeviceId: "com4",
            Component: Contracts.Enums.SensorComponent.GpuConnector, Metric: Contracts.Enums.SensorMetric.Voltage }).Value);

        var secondary = plugin.Reader.FindDevice("com4")!;
        TestAssert.True(secondary.ClearFaults(0x1234, 0xabcd), "Secondary meter accepted the command.");
        TestAssert.True(bus.Devices["COM4"].FaultClearCommand!.SequenceEqual(new byte[] { 14, 0x34, 0x12, 0xcd, 0xab }), "Unexpected fault mask.");
        TestAssert.Equal(null, bus.Devices["COM3"].FaultClearCommand);
        TestAssert.Equal(null, plugin.Reader.FindDevice("COM6"));
        TestAssert.Equal(null, plugin.Reader.FindDevice("COM99"));
        TestAssert.Throws<ArgumentException>(() => plugin.Reader.FindDevice("com5")!.ReadConfig());

        var store = new SensorStateStore([plugin]);
        var now = DateTimeOffset.UtcNow;
        store.Update(plugin.Descriptor.Id, sample, now);
        var snapshot = store.Snapshot(now, []);
        TestAssert.Equal(3, snapshot.AllSensors().Select(item => item.Identity.DeviceId).Distinct().Count());
        TestAssert.True(snapshot.Sensors.All(item => item.Identity.DeviceId == "com3"), "Existing source selections retain the primary.");
        var fault = snapshot with
        {
            AdditionalSensors = [.. snapshot.AdditionalSensors.Select(item => item.Identity is { DeviceId: "com4",
                Metric: Contracts.Enums.SensorMetric.FaultStatus } ? item with { Value = 0x08 } : item)]
        };
        var warnings = new Plugins.WireView.Analysis.Warnings.WireViewWarningSource().Observe(fault, new() { Enabled = true });
        TestAssert.Equal("com4", warnings.Single(item => item.Active).DeviceId);
        var expired = store.Snapshot(now + plugin.Descriptor.StaleAfter + TimeSpan.FromSeconds(1), []);
        TestAssert.True(expired.AdditionalSensors.All(item => item.Quality == Contracts.Enums.ReadingQuality.Stale), "Secondary readings expire too.");
        plugin.PollAsync(CancellationToken.None).GetAwaiter().GetResult();
        TestAssert.Equal(1, bus.Devices["COM6"].IdentityRequests);
    }

    private static void EditsOnlyTheSelectedWireView()
    {
        var bus = new FakeBus();
        var primary = bus.Plug("COM3");
        var other = bus.Plug("COM4");
        primary.Uid[0] = 3;
        other.Uid[0] = 4;
        using var reader = bus.CreateReader();
        reader.TryReadSensors(CancellationToken.None);
        TestAssert.Equal("COM4", reader.ReadAdditional(CancellationToken.None).Single().Port);
        var target = reader.FindDevice("com4")!;
        var initial = target.ReadConfig()!;
        var changes = initial with { FriendlyName = "Second meter" };
        TestAssert.Throws<RTXLens.Core.Configuration.ConfigurationConflictException>(() => reader.ApplyConfig(changes));
        var saved = target.ApplyConfig(changes);
        TestAssert.Equal(changes.FriendlyName, saved.FriendlyName);
        TestAssert.Equal("Test device", reader.ReadConfig()!.FriendlyName);
        TestAssert.Equal(0, primary.Writes);
        TestAssert.True(other.Writes > 0, "Only the selected port should receive configuration frames.");
        bus.Devices.Remove("COM4");
        TestAssert.False(target.ClearFaults(0, 0), "A disconnected port must not redirect to the remaining device.");
        TestAssert.Equal(null, primary.FaultClearCommand);
        TestAssert.Equal(0, reader.ReadAdditional(CancellationToken.None).Count());
        TestAssert.Equal(null, reader.FindDevice("com4"));
    }

    private static void PreviewsAndRestoresWithoutStoringOrRetargeting()
    {
        var bus = new FakeBus();
        var meter = bus.Plug("COM3");
        meter.Uid[0] = 4;
        var before = meter.Settings.ToArray();
        using var reader = bus.CreateReader();
        reader.TryReadSensors(CancellationToken.None);
        var config = reader.ReadIdentifiedConfig()!.Config;
        var display = config.Display! with { Rotation = 1 };
        var preview = reader.PreviewDisplay(config with { Display = display, FriendlyName = "Must not change" });
        TestAssert.Equal((byte)1, preview.Display!.Rotation);
        TestAssert.Equal(config.FriendlyName, preview.FriendlyName);
        TestAssert.Equal(2, meter.Writes);

        meter.Uid[0] = 5;
        TestAssert.Throws<RTXLens.Core.Configuration.ConfigurationConflictException>(() =>
            reader.PreviewDisplay(preview with { Display = config.Display }));
        TestAssert.Equal(2, meter.Writes);
        meter.Uid[0] = 4;
        reader.PreviewDisplay(preview with { Display = config.Display });
        TestAssert.Equal(4, meter.Writes);
        TestAssert.True(before.SequenceEqual(meter.Settings), "All original bytes must be restored.");
    }

    private static void InventoryUsesHardwareUidAcrossPortChanges()
    {
        var bus = new FakeBus();
        var pro = bus.Plug("COM3");
        pro.Uid[0] = 7;
        bus.Plug("COM4", 0x07);
        bus.Plug("COM5", 0x08);
        using var reader = bus.CreateReader();
        var devices = reader.DiscoverDevices(CancellationToken.None);
        TestAssert.Equal(2, devices.Length);
        var original = devices.Single(device => device.Port == "com3");
        TestAssert.True(original.HardwareId is not null && original.SupportsSettings, "Pro devices expose their identity and settings.");
        var phanteks = devices.Single(device => device.Port == "com5");
        TestAssert.True(phanteks.HardwareId is null && !phanteks.SupportsSettings, "An empty UID must not become a hardware ID.");
        bus.Devices.Clear();
        bus.Plug("COM9").Uid[0] = 7;
        TestAssert.Equal(original.HardwareId, reader.DiscoverDevices(CancellationToken.None).Single().HardwareId);
        TestAssert.Equal(0, pro.SensorRequests);
    }

    private static void HealthyPollsReadFreshFramesWithoutRediscovery()
    {
        var bus = new FakeBus();
        var device = bus.Plug("COM3");
        using var reader = bus.CreateReader();
        for (ushort volts = 11000; volts <= 12000; volts += 100)
        {
            device.Millivolts = volts;
            TestAssert.Equal(volts / 1000.0, reader.TryReadSensors(CancellationToken.None)?.ReportedAverageVoltageV);
        }

        TestAssert.Equal(11, device.SensorRequests);
        TestAssert.Equal(1, device.IdentityRequests);
        TestAssert.Equal(1, bus.Discoveries);
    }

    private static void RediscoversAfterUnplugAndRejectsAnUnsupportedReplacement()
    {
        var bus = new FakeBus();
        bus.Plug("COM3");
        using var reader = bus.CreateReader();
        TestAssert.Equal(12d, reader.TryReadSensors(CancellationToken.None)?.ReportedAverageVoltageV);

        bus.Devices.Clear();
        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is null, "Unplugging must stop publication.");
        TestAssert.Equal(string.Empty, reader.PortName);

        var other = bus.Plug("COM3", product: 0xff);
        bus.Plug("COM8", product: 0x06).Millivolts = 11950;
        TestAssert.Equal(11.95, reader.TryReadSensors(CancellationToken.None)?.ReportedAverageVoltageV);
        TestAssert.Equal("COM8", reader.PortName);
        TestAssert.Equal(0, other.SensorRequests);
    }

    private static void RechecksSamePortIdentityAfterFailedOpen()
    {
        var bus = new FakeBus();
        bus.Plug("COM3");
        using var reader = bus.CreateReader();
        TestAssert.Equal(12d, reader.TryReadSensors(CancellationToken.None)?.ReportedAverageVoltageV);

        var other = bus.Plug("COM3", product: 0xff);
        bus.FailNextOpen = true;
        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is null,
            "Rediscovery after an open failure must recheck the device identity, even on the same COM number.");
        TestAssert.Equal(2, bus.Discoveries);
        TestAssert.Equal(0, other.SensorRequests);
    }

    private static void ShortFrameDoesNotPublishPartialReadingsAndNextPollRecovers()
    {
        var bus = new FakeBus();
        var device = bus.Plug("COM3");
        device.FrameLength = 96;
        using var reader = bus.CreateReader();
        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is null, "A truncated frame must not publish readings.");
        device.FrameLength = 100;
        TestAssert.Equal(12d, reader.TryReadSensors(CancellationToken.None)?.ReportedAverageVoltageV);
    }

    private static void ReadsBothPhanteksSensorLayouts()
    {
        foreach (var (size, pinOffset) in new[] { (96, 8), (104, 16) })
        {
            var bus = new FakeBus();
            var device = bus.Plug("COM3", product: 0x08);
            var reply = new byte[size];
            BinaryPrimitives.WriteInt16LittleEndian(reply, 315);
            BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(2), 425);
            for (var index = 0; index < 6; index++)
            {
                var pin = reply.AsSpan(pinOffset + (index * 12));
                BinaryPrimitives.WriteInt16LittleEndian(pin, 12_000);
                BinaryPrimitives.WriteUInt32LittleEndian(pin[4..], (uint)(1250 + (index * 250)));
            }

            var totals = reply.AsSpan(pinOffset + 72);
            BinaryPrimitives.WriteUInt32LittleEndian(totals, 123_450);
            BinaryPrimitives.WriteUInt32LittleEndian(totals[4..], 11_250);
            BinaryPrimitives.WriteUInt16LittleEndian(totals[8..], 11_950);
            totals[10] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(totals[12..], 0x24);
            BinaryPrimitives.WriteUInt16LittleEndian(totals[14..], 0x08);
            device.SensorReply = reply;

            using var reader = bus.CreateReader();
            for (var check = 0; check < 2; check++)
            {
                var data = reader.TryReadSensors(CancellationToken.None)
                    ?? throw new InvalidOperationException($"Failed to decode the {size}-byte Phanteks frame.");
                TestAssert.Equal(12d, data.PinVoltage[0]);
                TestAssert.Equal(2.5, data.PinCurrent[5]);
                TestAssert.Equal(30d, data.PinPower[5]);
                TestAssert.Equal(123.45, data.TotalPowerW);
                TestAssert.Equal(11.25, data.TotalCurrentA);
                TestAssert.Equal<double?>(11.95, data.ReportedAverageVoltageV);
                TestAssert.Equal(31.5, data.TempInC);
                TestAssert.Equal(42.5, data.TempOutC);
                TestAssert.True(data is { ExtTemp1C: < 0, ExtTemp2C: < 0 }, "The Phanteks Edition has no external probe readings.");
                TestAssert.Equal(300, data.PsuCapabilityW);
                TestAssert.Equal((ushort)0x24, data.FaultStatus);
                TestAssert.Equal((ushort)0x08, data.FaultLog);
            }

            TestAssert.Equal(1, device.IdentityRequests);
            TestAssert.Equal(2, device.SensorRequests);
        }
    }

    private static void SupportsPhanteksFaultClearAndKeepsSettingsProOnly()
    {
        var bus = new FakeBus();
        var device = bus.Plug("COM3", product: 0x08);
        device.SensorReply = new byte[96];
        using var reader = bus.CreateReader();
        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is not null, "The Phanteks device should be discovered.");
        TestAssert.Throws<ArgumentException>(() => reader.ReadConfig());
        TestAssert.Throws<ArgumentException>(() => reader.ReadConfigRaw());
        TestAssert.Throws<ArgumentException>(() => reader.ApplyConfig(new()));

        TestAssert.True(reader.ClearFaults(0x1234, 0x5678), "The Phanteks Edition supports the shared fault-clear command.");
        TestAssert.True(device.FaultClearCommand.AsSpan().SequenceEqual(new byte[] { 0x0E, 0x34, 0x12, 0x78, 0x56 }),
            "The original masks should reach the device unchanged.");
    }

    private static void RejectsStandardWireViewII()
    {
        var bus = new FakeBus();
        var device = bus.Plug("COM3", product: 0x07);
        using var reader = bus.CreateReader();

        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is null,
            "The shared WireView II greeting must not enable support for the standard model.");
        TestAssert.Equal(1, device.IdentityRequests);
        TestAssert.Equal(0, device.SensorRequests);
    }

    private static void RejectsMismatchedWireViewWelcomeAndProduct()
    {
        var bus = new FakeBus();
        var device = bus.Plug("COM3", product: 0x08);
        device.Welcome = "Thermal Grizzly WireView Pro II";
        using var reader = bus.CreateReader();
        TestAssert.True(reader.TryReadSensors(CancellationToken.None) is null, "The greeting and protocol product must agree.");
        TestAssert.Equal(0, device.SensorRequests);
    }

    private static void CancelledPollDoesNotDiscoverOrOpenPorts()
    {
        var bus = new FakeBus();
        bus.Plug("COM4");
        using var reader = bus.CreateReader();
        reader.TryReadSensors(new CancellationToken(canceled: true));
        TestAssert.Equal(0, bus.Discoveries);
        TestAssert.Equal(0, bus.Opens);
    }

    private sealed class Device(byte product)
    {
        public byte Product { get; } = product;
        public byte[] Uid { get; } = new byte[12];
        public int FrameLength { get; set; } = 100;
        public ushort Millivolts { get; set; } = 12000;
        public int SensorRequests { get; set; }
        public int IdentityRequests { get; set; }
        public string Welcome { get; set; } = product is 0x07 or 0x08 ? "Thermal Grizzly WireView II" : "Thermal Grizzly WireView Pro II";
        public byte[]? SensorReply { get; set; }
        public byte[]? FaultClearCommand { get; set; }
        public byte[] Settings { get; } = WireViewConfigParserTests.CreateConfigBytes(72);
        public int Writes { get; set; }
    }

    private sealed class FakeBus
    {
        public Dictionary<string, Device> Devices { get; } = [];
        public int Discoveries { get; private set; }
        public int Opens { get; set; }
        public bool FailNextOpen { get; set; }

        public Device Plug(string name, byte product = 0x05) => Devices[name] = new Device(product);

        public WireViewProReader CreateReader() => new(NullLogger<WireViewPlugin>.Instance, () =>
        {
            Discoveries++;
            return [.. Devices.Keys];
        }, name => new Port(this, name));
    }

    private sealed class Port(FakeBus bus, string name) : IWireViewPort
    {
        private readonly Queue<byte> _response = new();
        private Device? _device;
        public string PortName => name;
        public int BytesToRead => _response.Count;
        public bool RtsEnable { get; set; }

        public bool Open()
        {
            bus.Opens++;
            if (bus.FailNextOpen)
            {
                bus.FailNextOpen = false;
                throw new IOException("Simulated disconnect while opening the port.");
            }
            return bus.Devices.TryGetValue(name, out _device);
        }

        public void Close() => _device = null;
        public void Dispose() => Close();
        public void DiscardInBuffer() => _response.Clear();

        public int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(count, BytesToRead);
            for (var i = 0; i < read; i++)
            {
                buffer[offset + i] = _response.Dequeue();
            }
            return read;
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            var device = _device ?? throw new IOException("The port is closed.");
            if (!bus.Devices.TryGetValue(name, out var connected) || !ReferenceEquals(device, connected))
            {
                throw new IOException("The open device was unplugged.");
            }
            byte[] reply;
            if (RtsEnable && count == 0)
            {
                reply = Encoding.ASCII.GetBytes(device.Welcome + '\0');
            }
            else if (count == 1 && buffer[offset] == 0x01)
            {
                device.IdentityRequests++;
                reply = [0xef, device.Product, 7];
            }
            else if (count == 1 && buffer[offset] == 0x02)
            {
                reply = device.Uid;
            }
            else if (count == 1 && buffer[offset] == 0x04)
            {
                device.SensorRequests++;
                reply = device.SensorReply ?? new byte[device.FrameLength];
                if (device.SensorReply is null)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(92), device.Millivolts);
                }
            }
            else if (count == 1 && buffer[offset] == 0x05)
            {
                reply = device.Settings;
            }
            else if (count > 2 && buffer[offset] == 0x06)
            {
                device.Writes++;
                buffer.AsSpan(offset + 2, count - 2).CopyTo(device.Settings.AsSpan(buffer[offset + 1]));
                reply = [];
            }
            else if (count == 6 && buffer[offset] == 0xF2)
            {
                device.Writes++;
                reply = [];
            }
            else if (count == 5 && buffer[offset] == 0x0E)
            {
                device.FaultClearCommand = buffer.AsSpan(offset, count).ToArray();
                reply = [];
            }
            else
            {
                throw new InvalidOperationException("Unexpected command during a read-only sensor poll.");
            }

            foreach (var value in reply)
            {
                _response.Enqueue(value);
            }
        }
    }
}
