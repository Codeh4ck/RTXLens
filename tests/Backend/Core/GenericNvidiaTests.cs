using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Hardware.Nvidia;
using RTXLens.Plugins.GenericNvidia;
using RTXLens.Plugins.GenericNvidia.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Hardware.Nvidia.Mapping;
using RTXLens.Tests.Infrastructure;
using RTXLens.Tests.TestDoubles;

namespace RTXLens.Tests.Core;

internal static class GenericNvidiaTests
{
    public static void Run(TestRunner runner)
    {
        runner.Run(PollsExtraCardsOnlyDuringIdentification);
        runner.Run(IdentificationRechecksIdentityBetweenGpuPolls);
        runner.Run(PollsOnlyRequestedCardsAndSharesAstralData);
        runner.Run(PollsAllAstralsWithoutReplacingTheSelectedGpu);
        runner.Run(IsolatesDriverFailuresAndRecoversByPciId);
        runner.Run(DecodesPawnIoThermalSamples);
        runner.Run(DecodesDriverTemperaturesForEachSupportedGeneration);
        runner.Run(RecoversTheSameGpuAfterInvalidation);
        runner.Run(PinLossDropsTheCachedSample);
        runner.Run(TemporaryDisappearanceAndSensorFailureRecoverIndependently);
        runner.Run(OnlyExplicitUnsupportedResultsAreCached);
        runner.Run(ReportsDriverStageTimings);
        runner.Run(ReadsFreshGpuValuesAtEveryScheduledPoll);
        runner.Run(PreservesSelectedIdentityWhenEnumerationChanges);
        runner.Run(MapsSingleAndMultipleFansByCoolerIdWithoutInventingDuty);
        runner.Run(MapsCoreVoltageHotspotAndBoardPower);
        runner.Run(StreamsNvmlDiagnosticsForTheSelectedGpu);
        runner.Run(ReadsCrossbarAndSystemByNativeDomainIndex);
        runner.Run(StreamsIndependentDomainClocksWithTheirMeasurementTime);
        runner.Run(InputVoltagePrefersMeasurementsAndUsesConnectorRatioOnlyAsFallback);
        runner.Run(RecognizesAstralCapabilitiesAndKeepsStableGpuIdentity);
        runner.Run(DecodesPhysicalPinOrderAndRejectsIncompleteFrames);
        runner.Run(PollsAstralPinsIndependentlyOfGpuStatus);
        runner.Run(PinFailurePreservesTimeAndDoesNotStopClocks);
        runner.Run(MigrationPreservesExistingThresholdsAndDefaults);
        runner.Run(LegacyThresholdPrecedenceSurvivesThePluginMove);
    }

    private static void IdentificationRechecksIdentityBetweenGpuPolls()
    {
        var clock = new TestTimeProvider();
        var source = new TestNvidiaHardwareSource
        {
            Devices = [new("pci-a", "a", "RTX 5090") { SubsystemId = 0x89E31043 }],
            ReadDevice = _ => [new("GPU Board", SensorType.Power, 0, 100)]
        };
        source.Uuids["pci-a"] = "GPU-A";
        using var reader = new NvidiaTelemetryReader(source, clock);
        reader.GetInventory(CancellationToken.None);
        var factory = new GenericNvidiaPluginFactory(reader);
        using var plugin = factory.Create(factory.CreateDefaultSettings());
        var session = reader.Identification(new(null)).Session;

        for (var cycle = 0; cycle < 2; cycle++)
        {
            clock.Advance(TimeSpan.FromSeconds(4));
            _ = plugin.PollAsync(CancellationToken.None).Result;
            TestAssert.Equal("GPU-A", reader.Identification(new(session)).Gpus.Single().HardwareId);

            clock.Advance(TimeSpan.FromSeconds(1));
            if (cycle == 1)
            {
                source.Uuids["pci-a"] = "GPU-B";
            }

            // Another plugin can rediscover devices before the next NVIDIA sample.
            reader.GetDevices();
            var frame = reader.Identification(new(session));
            if (cycle == 0)
            {
                TestAssert.Equal("GPU-A", frame.Gpus.Single().HardwareId);
            }
            else
            {
                TestAssert.Equal(0, frame.Gpus.Length);
            }
        }
    }

    private static void PollsExtraCardsOnlyDuringIdentification()
    {
        var clock = new TestTimeProvider();
        var source = new TestNvidiaHardwareSource
        {
            Devices = [new("pci-a", "a", "RTX 5090"), new("pci-b", "b", "RTX 5090")],
            ReadDevice = _ => [new("GPU Board", SensorType.Power, 0, 100)]
        };
        source.Uuids["pci-a"] = "GPU-A";
        source.Uuids["pci-b"] = "GPU-B";
        using var reader = new NvidiaTelemetryReader(source, clock);
        reader.GetInventory(CancellationToken.None);
        var factory = new GenericNvidiaPluginFactory(reader);
        using var plugin = factory.Create(factory.CreateDefaultSettings());
        var session = reader.Identification(new(null)).Session;
        TestAssert.Throws<ArgumentException>(() => reader.Identification(new(null)));
        var sample = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(0, sample.AdditionalSensors.Length);
        TestAssert.Equal(1, reader.GetTelemetry().Length);
        TestAssert.Equal(2, reader.Identification(new(session)).Gpus.Length);
        clock.Advance(TimeSpan.FromSeconds(6));
        TestAssert.Throws<ArgumentException>(() => reader.Identification(new(session)));
        _ = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(3, source.Reads);
        var next = reader.Identification(new(null)).Session;
        reader.Identification(new(next, true));
        TestAssert.Throws<ArgumentException>(() => reader.Identification(new(next)));
    }

    private static void PollsAllAstralsWithoutReplacingTheSelectedGpu()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Devices = [.. Enumerable.Range(1, 3).Select(i => new NvidiaDevice($"pci-{i}", $"/gpu-nvidia/{i - 1}", "RTX 5090")
            { SubsystemId = 0x89E31043 })];
        source.ReadDevice = device => [new("GPU Core", SensorType.Temperature, 0, device.Id == "pci-2" ? 90 : 50)];
        source.Pins = [.. Enumerable.Range(1, 6).Select(pin => new NvidiaSensor($"12VHPWR Pin {pin}", SensorType.Current, pin, 1))];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var factory = new Plugins.Asus.Factories.AsusPluginFactory(clock, new(), reader);
        using var asus = factory.Create(factory.CreateDefaultSettings());
        var pins = asus.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(3, source.PinReads);
        TestAssert.Equal("pci-1", pins.Sensors.First().Identity.DeviceId);
        TestAssert.Equal(2, pins.AdditionalSensors.Select(item => item.Identity.DeviceId).Distinct().Count());
        var generic = new GenericNvidiaPluginFactory(reader);
        using var gpu = generic.Create(generic.CreateDefaultSettings());
        var status = gpu.PollAsync(CancellationToken.None).Result;
        TestAssert.True(status.AdditionalSensors.Select(item => item.Identity.DeviceId).ToHashSet().SetEquals(["pci-2", "pci-3"]),
            "Each additional Astral needs its own GPU status.");

        var store = new RTXLens.Core.SensorStateStore([gpu]);
        store.Update(gpu.Descriptor.Id, status, clock.GetUtcNow());
        var warnings = generic.WarningSource.Observe(store.Snapshot(clock.GetUtcNow(), []), generic.CreateDefaultSettings() with { Enabled = true });
        TestAssert.Equal("pci-2", warnings.Single(item => item.Active).DeviceId);
    }

    private static void PollsOnlyRequestedCardsAndSharesAstralData()
    {
        var clock = new TestTimeProvider();
        var source = new TestNvidiaHardwareSource
        {
            Devices = [.. Enumerable.Range(1, 8).Select(i => new NvidiaDevice($"pci-{i}", $"/gpu-nvidia/{i - 1}", "RTX 5090")
                { SubsystemId = i <= 2 ? 0x89E31043u : 0 })],
            ReadDevice = device => [new("GPU Board", SensorType.Power, 0, device.Id == "pci-2" ? 350 : 400)],
            ReadDevicePins = device => [new("12VHPWR Connector", SensorType.Power, 1, device.Id == "pci-2" ? 325 : 380)]
        };
        source.Uuids["pci-2"] = "GPU-B";
        using var reader = new NvidiaTelemetryReader(source, clock);
        var factory = new GenericNvidiaPluginFactory(reader);
        var settings = factory.CreateDefaultSettings();
        using var plugin = factory.Create(settings);
        plugin.PollAsync(CancellationToken.None).GetAwaiter().GetResult();
        TestAssert.Equal(1, source.Reads);
        var options = new GenericNvidiaOptions("pci-1") { PollingMode = GpuPollingMode.Multiple, AdditionalDeviceIds = ["pci-1", "pci-2", "pci-8"] };
        plugin.ApplySettings(GenericNvidiaSettings.WithOptions(settings, options));
        var primary = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal("pci-1", primary.Sensors.Single().Identity.DeviceId);
        reader.ReadAstralPins("pci-2", CancellationToken.None, out var cached, staleAfter: TimeSpan.FromSeconds(1));
        TestAssert.Equal("pci-2", cached!.Device.Id);
        var cards = reader.GetTelemetry();
        TestAssert.Equal(3, cards.Length);
        TestAssert.Equal(2, source.PinReads);
        TestAssert.Equal(4, source.Reads);
        TestAssert.Equal(4, source.ClockReads);
        var second = cards.Single(gpu => gpu.DeviceId == "pci-2");
        TestAssert.Equal("GPU-B", second.HardwareId);
        TestAssert.Equal<double?>(325, second.DisplayWatts);
        TestAssert.Equal<double?>(350, second.BoardWatts);
        TestAssert.Equal<double?>(400, cards.Single(gpu => gpu.DeviceId == "pci-8").DisplayWatts);
        clock.Advance(TimeSpan.FromSeconds(2));
        TestAssert.Equal<double?>(350, reader.GetTelemetry().Single(gpu => gpu.DeviceId == "pci-2").DisplayWatts);
        plugin.ApplySettings(GenericNvidiaSettings.WithOptions(settings, options with { PollingMode = GpuPollingMode.All }));
        plugin.PollAsync(CancellationToken.None).GetAwaiter().GetResult();
        TestAssert.Equal(8, reader.GetTelemetry().Length);
        TestAssert.Equal(12, source.Reads);
        TestAssert.Equal(12, source.ClockReads);
        source.ResolveUuid = id => id == "pci-3" ? throw new NvidiaSessionLostException("NVML", 15) : id;
        var inventory = reader.GetInventory(CancellationToken.None);
        TestAssert.Equal(null, inventory.Single(item => item.Device.Id == "pci-3").Uuid);
        TestAssert.Equal(7, inventory.Count(item => item.Uuid is not null));
        clock.Advance(TimeSpan.FromSeconds(6));
        TestAssert.True(reader.GetTelemetry().All(gpu => gpu.Readings.Length == 0 && gpu.Pins is null), "Expired data must not be presented as live.");
    }

    private static void IsolatesDriverFailuresAndRecoversByPciId()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        var first = source.Devices.Single();
        var second = first with { Id = "pci-2", LegacyId = "/gpu-nvidia/1" };
        source.Devices = [first, second];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var options = new GenericNvidiaOptions { PollingMode = GpuPollingMode.All };
        TestAssert.Equal(first.Id, Poll()!.Device.Id);
        source.ReadDevice = device => device.Id == first.Id ? throw new TimeoutException("Timed out") : source.Sensors;
        TestAssert.True(Poll() is null, "A timeout must not select the other GPU.");
        TestAssert.Equal("Timed out", reader.GetTelemetry().Single(gpu => gpu.Primary).Error);
        TestAssert.Equal(1, reader.GetTelemetry().Single(gpu => !gpu.Primary).Readings.Length);
        source.ReadDevice = device => device.Id == first.Id ? throw new NvidiaSessionLostException("NVAPI", -10) : source.Sensors;
        TestAssert.True(Poll() is null, "The reset GPU must be unavailable during recovery.");
        TestAssert.Equal(1, source.Resets);
        TestAssert.Equal(1, reader.GetTelemetry().Single(gpu => !gpu.Primary).Readings.Length);
        source.ReadDevice = null;
        source.Devices = [second];
        clock.Advance(TimeSpan.FromSeconds(5));
        TestAssert.True(Poll() is null, "Automatic selection must stay on the original card.");
        TestAssert.Equal("Disconnected", reader.GetTelemetry().Single(gpu => gpu.Primary).Error);
        source.Devices = [second with { LegacyId = first.LegacyId }, first with { LegacyId = second.LegacyId }];
        clock.Advance(TimeSpan.FromSeconds(5));
        TestAssert.Equal(first.Id, Poll()!.Device.Id);
        return;
        NvidiaSample? Poll() => reader.ReadGpus(options, TimeSpan.FromSeconds(5), null, CancellationToken.None, out _);
    }

    private static void RecoversTheSameGpuAfterInvalidation()
    {
        foreach (var selection in new string?[] { null, "/gpu-nvidia/0", "pci-first" })
        {
            var clock = new TestTimeProvider();
            var source = Source();
            var target = source.Devices.Single();
            using var reader = new NvidiaTelemetryReader(source, clock);
            var factory = new GenericNvidiaPluginFactory(reader);
            using var plugin = factory.Create(GenericNvidiaSettings.WithOptions(factory.CreateDefaultSettings(), new() { DeviceId = selection }));
            TestAssert.Equal(PluginState.Ready, plugin.PollAsync(CancellationToken.None).Result.State);

            source.BeforeClocks = () => NvidiaDriverStatus.NvApi(-10);
            var lost = plugin.PollAsync(CancellationToken.None).Result;
            TestAssert.Equal(PluginState.NoDevice, lost.State);
            TestAssert.Equal(0, lost.Sensors.Length);
            TestAssert.Equal(1, source.Resets);
            source.BeforeClocks = null;
            source.Devices = [new("second", "/gpu-nvidia/0", target.Name), target with { LegacyId = "/gpu-nvidia/1" }];
            TestAssert.Equal(PluginState.NoDevice, plugin.PollAsync(CancellationToken.None).Result.State);
            TestAssert.Equal(2, source.Reads);
            clock.Advance(TimeSpan.FromSeconds(5));
            var recovered = plugin.PollAsync(CancellationToken.None).Result;
            TestAssert.Equal(PluginState.Ready, recovered.State);
            TestAssert.Equal(target.Id, recovered.Sensors.Single().Identity.DeviceId);
        }
    }

    private static void PinLossDropsTheCachedSample()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Devices = [source.Devices[0] with { SubsystemId = 0x89E31043 }];
        using var reader = new NvidiaTelemetryReader(source, clock);
        reader.ReadGpu(null, TimeSpan.FromSeconds(30), null, CancellationToken.None, out _);
        source.BeforePins = () => NvidiaDriverStatus.NvApi(-10);
        TestAssert.True(reader.ReadAstralPins(null, CancellationToken.None, out var cached) is null && cached is null, "Lost pins clear the shared session.");
        source.BeforePins = null;
        clock.Advance(TimeSpan.FromSeconds(5));
        TestAssert.True(reader.ReadAstralPins(null, CancellationToken.None, out cached) is null, "Rediscovery alone cannot signal pin recovery.");
        source.Pins = [new("12VHPWR Pin 1", SensorType.Current, 1, 2)];
        TestAssert.True(reader.ReadAstralPins(null, CancellationToken.None, out cached) is not null && cached is null, "Old GPU data must not survive a reset.");
    }

    private static void TemporaryDisappearanceAndSensorFailureRecoverIndependently()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        var devices = source.Devices;
        var temperature = new NvidiaSensor("GPU Core", SensorType.Temperature, 0, 55);
        var clockSensor = source.Sensors.Single();
        using var reader = new NvidiaTelemetryReader(source, clock);
        var factory = new GenericNvidiaPluginFactory(reader);
        using var plugin = factory.Create(factory.CreateDefaultSettings());
        source.Sensors = [clockSensor, temperature];
        var original = plugin.PollAsync(CancellationToken.None).Result.Sensors.Single(r => r.Identity.Metric == SensorMetric.Temperature);
        source.Sensors = [clockSensor];
        clock.Advance(TimeSpan.FromSeconds(1));
        var partial = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(PluginState.Ready, partial.State);
        var missing = partial.Sensors.Single(r => r.Identity == original.Identity);
        TestAssert.Equal(ReadingQuality.Unavailable, missing.Quality);
        TestAssert.Equal<double?>(null, missing.Value);
        TestAssert.Equal(original.ObservedAt, missing.ObservedAt);

        source.Devices = [];
        clock.Advance(TimeSpan.FromSeconds(5));
        TestAssert.Equal(PluginState.NoDevice, plugin.PollAsync(CancellationToken.None).Result.State);
        source.Devices = devices;
        source.Sensors = [temperature];
        clock.Advance(TimeSpan.FromSeconds(5));
        var recovered = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(PluginState.Ready, recovered.State);
        TestAssert.Equal(clock.GetUtcNow(), recovered.Sensors.Single().ObservedAt);

        var lostDiagnostics = new LostDiagnostics();
        TestAssert.True(reader.ReadGpu(null, TimeSpan.FromSeconds(5), lostDiagnostics, CancellationToken.None, out var discarded) is null
            && discarded.Length == 0, "NVML loss must discard the whole sample, including successful NVAPI reads.");
    }

    private sealed class LostDiagnostics : INvidiaDiagnosticsReader
    {
        public NvidiaDiagnostics? Read(string deviceId)
        {
            NvidiaDriverStatus.Nvml(15);
            return null;
        }
    }

    private static void OnlyExplicitUnsupportedResultsAreCached()
    {
        var support = new NvidiaQuerySupport<string>();
        TestAssert.False(support.NvApi("temp", -1), "Transient NVAPI errors produce no value.");
        TestAssert.True(support.CanQuery("temp"), "Transient failures retry next poll.");
        TestAssert.False(support.NvApi("temp", -104), "Unsupported readings produce no value.");
        TestAssert.False(support.CanQuery("temp"), "Unsupported calls are skipped.");
        TestAssert.False(support.Nvml("power", 3), "NVML unsupported is local to the capability.");
        TestAssert.False(support.CanQuery("power"), "Skip unsupported NVML power calls.");
        TestAssert.True(support.CanQuery("clock"), "Other capabilities remain available.");
        TestAssert.Throws<NvidiaSessionLostException>(() => support.Nvml("clock", 15));
        TestAssert.True(new NvidiaQuerySupport<string>().CanQuery("power"), "New driver sessions probe capabilities again.");
    }

    private static void ReportsDriverStageTimings()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Devices = [source.Devices[0] with { SubsystemId = 0x89E31043 }];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var diagnostics = new FakeDiagnosticsReader(clock.GetUtcNow());
        var timings = new NvidiaPollTimings();
        reader.ReadGpu(null, TimeSpan.FromSeconds(5), diagnostics, CancellationToken.None, out _, timings);
        foreach (var stage in new[] { "GPU readings", "internal clocks", "NVML diagnostics" })
        {
            TestAssert.True(timings.ToString().Contains(stage), $"Missing timing for {stage}.");
        }
        timings.Clear();
        reader.ReadAstralPins(null, CancellationToken.None, out _, timings);
        TestAssert.True(timings.ToString().StartsWith("Astral pin reads"), "Pin timings are independent.");
    }

    private static void DecodesPawnIoThermalSamples()
    {
        TestAssert.Equal<float?>(42.5f, PawnIoThermalReader.DecodeHotspot(0x40002a80));
        TestAssert.Equal<float?>(null, PawnIoThermalReader.DecodeHotspot(0x2a80));
        TestAssert.Equal<float?>(null, PawnIoThermalReader.DecodeHotspot(uint.MaxValue));
        var sensors = new List<NvidiaSensor>();
        PawnIoThermalReader.AddMemoryTemperatures([0, 3, 46, 0x80000000, 42], sensors);
        PawnIoThermalReader.AddMemoryTemperatures([0, 48, 10], sensors);
        var chips = GenericNvidiaSnapshotMapper.Create(Sample([.. sensors]));
        TestAssert.Equal(2, chips.Length);
        TestAssert.True(chips.All(r => r.Identity.Component == SensorComponent.GpuMemoryChip && r.Unit == SensorUnit.Celsius), "Chip identity is distinct from memory junction.");
        TestAssert.Equal<double?>(42, chips.Single(r => r.Identity.Channel == 3).Value);
    }

    private static void DecodesDriverTemperaturesForEachSupportedGeneration()
    {
        uint[] channels = [0, (38 * 256) + 128, 46 * 256, 0, 0, 0, 0, 57 * 256, 0, 69 * 256];
        foreach (var (model, primaryName, junction) in new[]
        {
            ("RTX 2080 Ti", "GPU Hot Spot", 69), ("RTX 3080", "GPU Hot Spot", 69),
            ("RTX 4090", "GPU Hot Spot", 57), ("RTX 5090", "GPU Core", 46)
        })
        {
            var layout = NvidiaGpuDriverReader.ThermalLayout("NVIDIA GeForce " + model)!.Value;
            var sensors = new List<NvidiaSensor>();
            NvidiaGpuDriverReader.AddExtendedTemperatures(sensors, layout, channels);
            TestAssert.Equal<float?>(38.5f, sensors.Single(sensor => sensor.Name == primaryName).Value);
            TestAssert.Equal<float?>(junction, sensors.Single(sensor => sensor.Name == "GPU Memory Junction").Value);

            sensors.Clear();
            NvidiaGpuDriverReader.AddExtendedTemperatures(sensors, layout, channels.AsSpan(0, 2));
            TestAssert.Equal(primaryName, sensors.Single().Name);

            sensors.Clear();
            NvidiaGpuDriverReader.AddExtendedTemperatures(sensors, layout, [0, uint.MaxValue, 0]);
            TestAssert.Equal(0, sensors.Count);
        }

        TestAssert.True(NvidiaGpuDriverReader.ThermalLayout("NVIDIA GeForce RTX 6090") is null,
            "Unknown generations use driver-labelled thermal targets.");
    }

    private static void ReadsFreshGpuValuesAtEveryScheduledPoll()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        using var reader = new NvidiaTelemetryReader(source, clock);
        var first = reader.ReadGpu(null, TimeSpan.FromSeconds(5), null, CancellationToken.None, out _)!;
        clock.Advance(TimeSpan.FromMilliseconds(700));
        var second = reader.ReadGpu(first.Device.LegacyId, TimeSpan.FromSeconds(5), null, CancellationToken.None, out _)!;
        TestAssert.Equal(2, source.Reads);
        TestAssert.Equal(clock.GetUtcNow(), second.ObservedAt);
        clock.Advance(TimeSpan.FromMilliseconds(301));
        reader.ReadGpu(first.Device.Id, TimeSpan.FromSeconds(5), null, CancellationToken.None, out _);
        TestAssert.Equal(3, source.Reads);
    }

    private static void PreservesSelectedIdentityWhenEnumerationChanges()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        using var reader = new NvidiaTelemetryReader(source, clock);
        var selected = reader.ReadGpu("pci-first", TimeSpan.FromSeconds(5), null, CancellationToken.None, out _)!;
        source.Devices = [new("pci-other", "/gpu-nvidia/0", "NVIDIA GeForce RTX 4080"), new("pci-first", "/gpu-nvidia/1", "NVIDIA GeForce RTX 5090")];
        reader.GetDevices(refresh: true);
        TestAssert.Equal(selected.Device.Id, reader.ReadGpu("pci-first", TimeSpan.FromSeconds(5), null, CancellationToken.None, out _)!.Device.Id);
        TestAssert.True(reader.ReadGpu("removed-device", TimeSpan.FromSeconds(5), null, CancellationToken.None, out _) is null, "A missing explicit selection must not switch GPUs.");
    }

    private static void MapsSingleAndMultipleFansByCoolerIdWithoutInventingDuty()
    {
        var sample = Sample([
            new("GPU Fan", SensorType.Fan, 4, 1200),
            new("GPU Fan", SensorType.Control, 4, 40)]);
        var readings = GenericNvidiaSnapshotMapper.Create(sample);
        TestAssert.Equal(1, readings.Single(reading => reading.Identity.Metric == SensorMetric.FanSpeed).Identity.Channel);
        TestAssert.Equal<double?>(40, readings.Single(reading => reading.Identity.Metric == SensorMetric.FanDuty).Value);

        readings = GenericNvidiaSnapshotMapper.Create(Sample([
            new("GPU Fan 2", SensorType.Fan, 8, 1500),
            new("GPU Fan 1", SensorType.Fan, 4, 1200),
            new("GPU Fan 2", SensorType.Control, 8, 50)]));
        TestAssert.Equal<double?>(1200, readings.Single(reading => reading.Identity is { Metric: SensorMetric.FanSpeed, Channel: 1 }).Value);
        TestAssert.Equal(2, readings.Single(reading => reading.Identity.Metric == SensorMetric.FanDuty).Identity.Channel);

        readings = GenericNvidiaSnapshotMapper.Create(Sample([new("GPU", SensorType.Fan, 1, 0)]));
        TestAssert.Equal<double?>(0, readings.Single().Value);
    }

    private static void MapsCoreVoltageHotspotAndBoardPower()
    {
        var readings = GenericNvidiaSnapshotMapper.Create(Sample([
            new("GPU Core Voltage", SensorType.Voltage, 0, 0.925f),
            new("GPU Hot Spot", SensorType.Temperature, 2, 75),
            new("GPU Board", SensorType.Power, 0, 400)]));
        TestAssert.Equal(3, readings.Length);
        TestAssert.Equal<double?>(400, readings.Single(reading => reading.Identity.Component == SensorComponent.GpuBoard).Value);
        TestAssert.False(readings.Any(reading => reading.Identity.Component == SensorComponent.GpuConnector), "Board power remains a separate metric.");
        TestAssert.Equal(SensorUnit.Volts, readings.Single(reading => reading.Identity.Component == SensorComponent.GpuCore).Unit);
        TestAssert.Equal<double?>(75, readings.Single(reading => reading.Identity.Component == SensorComponent.GpuHotspot).Value);
    }

    private static void ReadsCrossbarAndSystemByNativeDomainIndex()
    {
        using var reader = new NvidiaIdentityReader();
        var readings = reader.ReadDomainClocks("pci-first", 1, Measure);
        TestAssert.Equal(2, readings.Length);
        TestAssert.Equal<float?>(2509, readings.Single(sensor => sensor.Name == "GPU Crossbar").Value);
        TestAssert.Equal<float?>(2869, readings.Single(sensor => sensor.Name == "GPU System").Value);
        return;

        static int Measure(nint handle, ref NvidiaIdentityReader.ClockMeasurement request)
        {
            TestAssert.Equal((nint)1, handle);
            TestAssert.Equal(0x1000Cu, request.Version);
            request.FrequencyKHz = request.DomainIndex switch
            {
                1 => 2_509_000, // Crossbar
                2 => 2_869_000, // System
                4 => 17_517_000, // Memory
                _ => throw new InvalidOperationException("Unexpected NVAPI clock domain.")
            };
            return 0;
        }
    }

    private static void StreamsIndependentDomainClocksWithTheirMeasurementTime()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.DomainClocks = [new("GPU Crossbar", SensorType.Clock, 0, 2010.5f)];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var factory = new GenericNvidiaPluginFactory(reader);
        var settings = factory.CreateDefaultSettings() with { PollIntervalMs = 250 };
        using var plugin = factory.Create(settings);

        var first = plugin.PollAsync(CancellationToken.None).Result;
        var crossbar = first.Sensors.Single(item => item.Identity.Component == SensorComponent.GpuCrossbar);
        TestAssert.Equal("pci-first", crossbar.Identity.DeviceId);
        TestAssert.Equal(SensorUnit.Megahertz, crossbar.Unit);
        TestAssert.Equal<double?>(2010.5, crossbar.Value);
        TestAssert.False(first.Sensors.Any(item => item.Identity.Component == SensorComponent.GpuSystem), "An unsupported clock should be omitted.");

        clock.Advance(TimeSpan.FromMilliseconds(settings.PollIntervalMs));
        source.DomainClocks = [new("GPU Crossbar", SensorType.Clock, 0, 2100)];
        var second = plugin.PollAsync(CancellationToken.None).Result;
        var updated = second.Sensors.Single(item => item.Identity.Component == SensorComponent.GpuCrossbar);
        TestAssert.Equal<double?>(2100, updated.Value);
        TestAssert.Equal(clock.GetUtcNow(), updated.ObservedAt);
        TestAssert.Equal(2, source.ClockReads);

        plugin.ApplySettings(settings with { PollIntervalMs = 100 });
        clock.Advance(TimeSpan.FromMilliseconds(100));
        source.DomainClocks = [new("GPU Crossbar", SensorType.Clock, 0, null), new("GPU System", SensorType.Clock, 0, 1700)];
        var next = plugin.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(ReadingQuality.Unavailable, next.Sensors.Single(item => item.Identity.Component == SensorComponent.GpuCrossbar).Quality);
        TestAssert.Equal<double?>(1700, next.Sensors.Single(item => item.Identity.Component == SensorComponent.GpuSystem).Value);
        TestAssert.Equal(3, source.ClockReads);
    }

    private static void StreamsNvmlDiagnosticsForTheSelectedGpu()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Sensors = [.. source.Sensors, new("GPU PCIe Rx", SensorType.Throughput, 0, 1024)];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var diagnostics = new FakeDiagnosticsReader(clock.GetUtcNow());
        var factory = new GenericNvidiaPluginFactory(reader, diagnostics);
        using var plugin = factory.Create(factory.CreateDefaultSettings());

        var sample = plugin.PollAsync(CancellationToken.None).GetAwaiter().GetResult();
        var store = new RTXLens.Core.SensorStateStore([plugin]);
        store.Update(GenericNvidiaPlugin.PluginId, sample, clock.GetUtcNow());
        var receive = sample.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.ReceiveThroughput);
        var transmit = sample.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.TransmitThroughput);
        var state = sample.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.PerformanceState);

        TestAssert.Equal(PluginState.Ready, sample.State);
        TestAssert.Equal("pci-first", receive.Identity.DeviceId);
        TestAssert.Equal(SensorComponent.GpuPcie, receive.Identity.Component);
        TestAssert.Equal(SensorUnit.BytesPerSecond, receive.Unit);
        TestAssert.Equal<double?>(5_120_000_000d, receive.Value);
        TestAssert.Equal<double?>(0, transmit.Value);
        TestAssert.Equal(ReadingQuality.Valid, transmit.Quality);
        TestAssert.Equal<double?>(0, state.Value);
        TestAssert.Equal(ReadingQuality.Unavailable,
            sample.Sensors.Single(reading => reading.Identity.Metric == SensorMetric.ReplayCount).Quality);
    }

    private sealed class FakeDiagnosticsReader(DateTimeOffset observedAt) : INvidiaDiagnosticsReader
    {
        public NvidiaDiagnostics Read(string deviceId) => new(deviceId, observedAt, (ulong)NvidiaClockReason.SoftwarePowerCap,
            null, new NvidiaClockLimitDurations(2, null, null, null, null), 0, [0, 8],
            new NvidiaPcieDiagnostics(5, 5, 5, 16, 16, 32000, 32000, 0, 5_000_000, null, null),
            new NvidiaPowerLimits(600, 575, 400, 600));
    }

    private static void InputVoltagePrefersMeasurementsAndUsesConnectorRatioOnlyAsFallback()
    {
        var sensors = new[] { new NvidiaSensor("12VHPWR Connector", SensorType.Power, 0, 400), new NvidiaSensor("12VHPWR Connector", SensorType.Current, 0, 20) };
        TestAssert.Equal<double?>(20, GenericNvidiaSnapshotMapper.Create(Sample(sensors)).Single(reading => reading.Identity.Metric == SensorMetric.Voltage).Value);
        TestAssert.True(GenericNvidiaSnapshotMapper.Create(Sample(sensors)).Single(reading => reading.Identity.Metric == SensorMetric.Voltage).Derived,
            "The ratio sensor must preserve internal provenance without changing the displayed voltage label.");
        var stopped = new[] { sensors[0], sensors[1] with { Value = 0 } };
        TestAssert.False(GenericNvidiaSnapshotMapper.Create(Sample(stopped)).Any(reading => reading.Identity.Metric == SensorMetric.Voltage),
            "Zero connector current must not produce voltage from a division by zero.");
        var board = new[] { new NvidiaSensor("GPU Board", SensorType.Power, 0, 400), sensors[1] };
        TestAssert.False(GenericNvidiaSnapshotMapper.Create(Sample(board)).Any(reading => reading.Identity.Metric == SensorMetric.Voltage),
            "Board power must never be used to derive connector voltage.");
        sensors = [.. sensors, .. Enumerable.Range(1, 6).Select(pin => new NvidiaSensor($"12VHPWR Pin {pin}", SensorType.Voltage, pin, 12))];
        TestAssert.Equal<double?>(12, GenericNvidiaSnapshotMapper.Create(Sample(sensors)).Single(reading => reading.Identity.Metric == SensorMetric.Voltage).Value);
    }

    private static void RecognizesAstralCapabilitiesAndKeepsStableGpuIdentity()
    {
        var source = Source();
        using var reader = new NvidiaTelemetryReader(source, new TestTimeProvider());
        using var asus = new Plugins.Asus.Device.AsusGpuReader(reader);
        var factory = new Plugins.Asus.Factories.AsusPluginFactory(new TestTimeProvider(),
            new Plugins.Asus.Streaming.AsusStream(), reader);
        TestAssert.True(asus.Read(null, CancellationToken.None) is null, "An RTX 5090 name alone must not qualify as Astral.");
        TestAssert.Equal<bool?>(false, factory.HardwarePresent(factory.CreateDefaultSettings()));
        source.Devices = [source.Devices[0] with { SubsystemId = 0x89E31043 }];
        reader.GetDevices(refresh: true);
        TestAssert.Equal<bool?>(true, factory.HardwarePresent(factory.CreateDefaultSettings()));
        TestAssert.Equal("pci-first", asus.Read("/gpu-nvidia/0", CancellationToken.None)!.DeviceId);
    }

    private static void DecodesPhysicalPinOrderAndRejectsIncompleteFrames()
    {
        var frame = new byte[24];
        for (var index = 0; index < 6; index++)
        {
            var pair = frame.AsSpan(4 * index, 4);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(pair, 12000);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(pair[2..], (ushort)(1000 * index));
        }
        var pins = AstralBoard.DecodePins(frame);
        TestAssert.Equal<float?>(5, pins.Single(sensor => sensor is { Name: "12VHPWR Pin 1", Type: SensorType.Current }).Value);
        TestAssert.Equal<float?>(0, pins.Single(sensor => sensor is { Name: "12VHPWR Pin 6", Type: SensorType.Current }).Value);
        TestAssert.Equal<float?>(180, pins.Single(sensor => sensor is { Name: "12VHPWR Connector", Type: SensorType.Power }).Value);
        TestAssert.Equal(0, AstralBoard.DecodePins(frame.AsSpan(1)).Length);
        Array.Fill(frame, (byte)0xFF);
        TestAssert.Equal(0, AstralBoard.DecodePins(frame).Length);
    }

    private static void PollsAstralPinsIndependentlyOfGpuStatus()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Sensors = [.. source.Sensors, new("GPU Fan 1", SensorType.Fan, 1, 0), new("GPU Fan 1", SensorType.Control, 1, 30),
            new("GPU Fan 2", SensorType.Fan, 2, 900), new("GPU Fan 2", SensorType.Control, 2, 40)];
        source.Devices = [source.Devices[0] with { SubsystemId = 0x89E31043 },
            new("pci-other", "/gpu-nvidia/1", "GeForce RTX 4080")];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var asusFactory = new Plugins.Asus.Factories.AsusPluginFactory(clock, new Plugins.Asus.Streaming.AsusStream(), reader);
        using var asus = asusFactory.Create(asusFactory.CreateDefaultSettings());
        var factory = new GenericNvidiaPluginFactory(reader);
        using var generic = factory.Create(factory.CreateDefaultSettings());
        source.Pins = [.. Enumerable.Range(1, 6).Select(pin => new NvidiaSensor($"12VHPWR Pin {pin}", SensorType.Current, pin, 1))];
        var firstPins = asus.PollAsync(CancellationToken.None).Result;
        TestAssert.Equal(0, source.Reads);
        TestAssert.Equal(0, source.ClockReads);
        TestAssert.Equal(1, source.PinReads);
        TestAssert.True(firstPins.Sensors.Any(reading => reading.Identity.Component == SensorComponent.GpuPin && reading.Value == 1),
            "Pins are available before NVIDIA starts.");
        generic.PollAsync(CancellationToken.None).GetAwaiter().GetResult();
        var start = clock.GetUtcNow();
        for (var tick = 0; tick < 5; tick++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(200));
            var fast = asus.PollAsync(CancellationToken.None).Result;
            TestAssert.Equal(clock.GetUtcNow(), fast.Sensors.First(sensor => sensor.Identity.Component == SensorComponent.GpuPin).ObservedAt);
            TestAssert.Equal(start, fast.Sensors.Single(sensor => sensor.Identity.Metric == SensorMetric.Clock).ObservedAt);
            var duty = fast.Sensors.Where(sensor => sensor.Identity is { Component: SensorComponent.GpuFan, Metric: SensorMetric.FanDuty })
                .OrderBy(sensor => sensor.Identity.Channel).ToArray();
            TestAssert.Equal(2, duty.Length);
            TestAssert.Equal<double?>(30, duty[0].Value);
            TestAssert.Equal<double?>(40, duty[1].Value);
            TestAssert.True(duty.All(sensor => sensor.ObservedAt == start), "Astral uses the cached fan duty and its original capture time.");
        }
        TestAssert.Equal(6, source.PinReads);
        TestAssert.Equal(1, source.Reads);
        TestAssert.Equal(1, source.ClockReads);
        generic.ApplySettings(factory.CreateDefaultSettings() with { PollIntervalMs = 200 });
        for (var tick = 0; tick < 5; tick++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(200));
            TestAssert.Equal(PluginState.Ready, generic.PollAsync(CancellationToken.None).Result.State);
        }
        TestAssert.Equal(6, source.Reads);
        TestAssert.Equal(6, source.PinReads);
        TestAssert.Equal(6, source.ClockReads);
        generic.ApplySettings(GenericNvidiaSettings.WithOptions(factory.CreateDefaultSettings(),
            new GenericNvidiaOptions { DeviceId = "pci-other" }));
        var other = generic.PollAsync(CancellationToken.None).Result;
        TestAssert.True(other.Sensors.All(reading => reading.Identity.DeviceId == "pci-other"), "The NVIDIA selection is independent.");
        TestAssert.False(asus.PollAsync(CancellationToken.None).Result.Sensors.Any(sensor => sensor.Identity.Metric == SensorMetric.Clock),
            "The Astral feed must never borrow another card's clock.");
        generic.Dispose();
        TestAssert.Equal(PluginState.Ready, asus.PollAsync(CancellationToken.None).Result.State);
    }

    private static void PinFailurePreservesTimeAndDoesNotStopClocks()
    {
        var clock = new TestTimeProvider();
        var source = Source();
        source.Devices = [source.Devices[0] with { SubsystemId = 0x89E31043 }];
        source.Pins = [.. Enumerable.Range(1, 6).Select(pin => new NvidiaSensor($"12VHPWR Pin {pin}", SensorType.Current, pin, 1))];
        using var reader = new NvidiaTelemetryReader(source, clock);
        var factory = new Plugins.Asus.Factories.AsusPluginFactory(clock, new Plugins.Asus.Streaming.AsusStream(), reader);
        using var asus = factory.Create(factory.CreateDefaultSettings());
        var first = asus.PollAsync(CancellationToken.None).Result;
        var measured = first.Sensors.First(sensor => sensor.Identity is { Component: SensorComponent.GpuPin, Metric: SensorMetric.Current });
        source.Pins = [];
        clock.Advance(TimeSpan.FromSeconds(10));
        var second = asus.PollAsync(CancellationToken.None).Result;
        var unavailable = second.Sensors.Single(sensor => sensor.Identity == measured.Identity);
        TestAssert.Equal(measured.ObservedAt, unavailable.ObservedAt);
        TestAssert.Equal(ReadingQuality.Unavailable, unavailable.Quality);
        var nvidia = new GenericNvidiaPluginFactory(reader);
        using var gpu = nvidia.Create(nvidia.CreateDefaultSettings());
        TestAssert.True(unavailable.Value is null && gpu.PollAsync(CancellationToken.None).Result.Sensors.Any(sensor => sensor.Value == 1500),
            "Missing pins must leave GPU Status live.");
    }

    private static void MigrationPreservesExistingThresholdsAndDefaults()
    {
        using var reader = new NvidiaTelemetryReader(Source(), new TestTimeProvider());
        var factory = new GenericNvidiaPluginFactory(reader);
        var fresh = GenericNvidiaSettings.GetOptions(factory.CreateDefaultSettings());
        TestAssert.Equal<double?>(81, fresh.CoreTemperatureWarningC);
        TestAssert.Equal<double?>(85, fresh.MemoryTemperatureWarningC);
        var legacy = new ServiceConfiguration { Plugins = new() { ["asus-astral"] = new() } };
        var upgraded = factory.MigrateConfiguration(legacy);
        var migrated = GenericNvidiaSettings.GetOptions(upgraded.Plugins[factory.Id]);
        TestAssert.Equal<double?>(84, migrated.CoreTemperatureWarningC);
        TestAssert.Equal<double?>(95, migrated.MemoryTemperatureWarningC);
        TestAssert.False(legacy.Plugins.ContainsKey(factory.Id), "Migration must not mutate its baseline.");
    }

    private static void LegacyThresholdPrecedenceSurvivesThePluginMove()
    {
        using var reader = new NvidiaTelemetryReader(Source(), new TestTimeProvider());
        var factory = new GenericNvidiaPluginFactory(reader);
        var legacy = new ServiceConfiguration
        {
            Plugins = new() { ["asus-astral"] = new() { Options = System.Text.Json.JsonSerializer.SerializeToElement(new { CoreTemperatureWarningC = 90 }) } },
            Warnings = new()
            {
                AdditionalSettings = new()
                {
                    ["coreTemperatureC"] = System.Text.Json.JsonSerializer.SerializeToElement(81),
                    ["memoryTemperatureC"] = System.Text.Json.JsonSerializer.SerializeToElement(87)
                }
            }
        };
        var migrated = factory.MigrateConfiguration(legacy);
        var options = GenericNvidiaSettings.GetOptions(migrated.Plugins[factory.Id]);
        TestAssert.Equal<double?>(90, options.CoreTemperatureWarningC);
        TestAssert.Equal<double?>(87, options.MemoryTemperatureWarningC);
        TestAssert.True(migrated.Warnings.AdditionalSettings is null, "Consumed legacy settings must not override the new plugin again.");
    }

    private static TestNvidiaHardwareSource Source() => new()
    {
        Devices = [new("pci-first", "/gpu-nvidia/0", "NVIDIA GeForce RTX 5090")],
        Sensors = [new("GPU Core", SensorType.Clock, 0, 1500)]
    };

    private static NvidiaSample Sample(NvidiaSensor[] sensors) => new(new("gpu", "/gpu-nvidia/0", "NVIDIA GeForce RTX 5090"), DateTimeOffset.UtcNow, sensors);
}
