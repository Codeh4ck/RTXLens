using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Presentation.Performance.Comparison;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Monitoring;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Performance;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Performance;

internal static class PerformanceRecordingTests
{
    public static void Run(TestRunner runner)
    {
        runner.Run(TemperaturesIncludeReportedWireViewSensors);
        runner.Run(ClearRemovesSessionDataAndRetainsLiveSelections);
        runner.Run(GpuMetricsRetainSourcesUnitsAndReportedFans);
        runner.Run(RecordsOnlyMeasuredForegroundFpsAndPreservesGaps);
        runner.Run(RecordsDesktopRefreshRateOnItsOwnLine);
        runner.Run(RecordsFrameTimesOnlyWhenSelectedAndPreservesCaptureBreaks);
        runner.Run(RecordsGpuDiagnosticsPerPhysicalCard);
        runner.Run(RecordsAndComparesAdditionalGpusByIdentity);
        runner.Run(RestoresLiveSourcesAfterSimulation);
        runner.Run(KeepsSimulatedSamplesOutOfLiveSelectors);
        runner.Run(BulkSelectionIsScopedAndNotifiesOnce);
        runner.Run(MsiSelectorsHideUnusedConnectorsAndKeepRecordedHistory);
        runner.Run(DisplayFramesBoundMemoryAndKeepExactHoverAndExport);
        runner.Run(HiddenPinUpdatesPreservePeaksAndRefreshOnReturn);
        runner.Run(RecordsMultipleSourcesWithoutFallbackOrDuplicateSamples);
        runner.Run(SelectionChangesRetainPreviousSamplesAndCreateGaps);
        runner.Run(DisconnectsStaleReadingsAndModeChangesBreakTheTrace);
        runner.Run(StopsAtTheMemoryLimitAndExportsAllCapturedTraces);
        runner.Run(DiscoversOnlySupportedMetricUnitsAndUniqueColors);
        runner.Run(ExportsOfflineHtmlWithSafeEmbeddedData);
        runner.Run(ImportsRecordingFilesAndEarlierHtmlExports);
        runner.Run(RejectsInvalidImportsWithoutChangingTheCurrentSession);
        runner.Run(ImportedSessionsPreserveGapsAndLiveSourceAvailability);
        runner.Run(DisabledPluginsDisappearAndReturnWithoutLosingRecordedSamples);
    }

    private static void RecordsAndComparesAdditionalGpusByIdentity()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var machine = Guid.NewGuid();
        HardwareDevice[] devices =
        [
            new("generic-nvidia", "gpu0", "RTX 5090", "GPU-A", []),
            new("generic-nvidia", "gpu1", "RTX 5090", "GPU-B", [])
        ];
        recorder.SetDevices(new(new(machine, "Test", devices, []), new(machine, 1, [], []), []), []);
        var frame = Frame(clock, 1);
        var first = frame.Sensors.Single(reading => reading.Identity is { DeviceId: "gpu0", Metric: SensorMetric.Temperature });
        frame = frame with { AdditionalSensors = [first with { Identity = first.Identity with { DeviceId = "gpu1" }, Value = 72 }] };
        recorder.Accept(frame);
        var traces = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Select(item => item.Trace)
            .Where(trace => trace.Identity is { PluginId: "generic-nvidia", Metric: SensorMetric.Temperature }).ToArray();
        TestAssert.Equal(2, traces.Length);
        recorder.SelectMany(traces.Select(item => item.Key), true);
        recorder.Start();
        recorder.Accept(frame);
        recorder.Stop();
        var recorded = recorder.CompletedSession();
        var imported = PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(recorded));
        var second = RecordingComparison.ForGpu(imported, "GPU-B");
        TestAssert.Equal("gpu1", second.Series.Single().Trace.DeviceId);
        var pair = new RecordingComparison(recorded, second).Metrics().Single().DefaultPair();
        TestAssert.Equal("GPU-B", pair.Baseline?.Trace.HardwareId);
        TestAssert.Equal("GPU-B", pair.Comparison?.Trace.HardwareId);
    }

    private static void TemperaturesIncludeReportedWireViewSensors()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var frame = Frame(clock, 1);
        frame = frame with
        {
            Sensors =
            [
                .. frame.Sensors,
                new(new("wireview-pro2", "com3", SensorComponent.MonitorBoard, SensorMetric.Temperature, 1),
                    SensorUnit.Celsius, 40, clock.GetUtcNow()),
                new(new("wireview-pro2", "com3", SensorComponent.MonitorBoard, SensorMetric.Temperature, 2),
                    SensorUnit.Celsius, 42, clock.GetUtcNow()),
                new(new("wireview-pro2", "com3", SensorComponent.ExternalProbe, SensorMetric.Temperature, 1),
                    SensorUnit.Celsius, 35, clock.GetUtcNow()),
                new(new("wireview-pro2", "com3", SensorComponent.ExternalProbe, SensorMetric.Temperature, 2),
                    SensorUnit.Celsius, 36, clock.GetUtcNow()),
                new(new("generic-nvidia", "gpu0", SensorComponent.GpuFan, SensorMetric.FanSpeed, 1),
                    SensorUnit.Rpm, 1500, clock.GetUtcNow())
            ]
        };
        recorder.Accept(frame);
        var temperatures = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Category == "Temperatures").ToArray();
        TestAssert.Equal(5, temperatures.Length);
        TestAssert.Equal(4, temperatures.Count(series => series.Trace.Identity.PluginId == "wireview-pro2"));
        TestAssert.True(temperatures.Any(series => series.Trace.Label.EndsWith("Board temp in", StringComparison.Ordinal)), "WireView board sensors need readable labels.");
        TestAssert.True(temperatures.Any(series => series.Trace.Label.EndsWith("External temp 2", StringComparison.Ordinal)), "External probe numbers must be retained.");
        recorder.SelectMany(temperatures.Select(series => series.Trace.Key), true);
        recorder.Start();
        recorder.Accept(frame);
        recorder.Stop();
        var session = recorder.CompletedSession();
        TestAssert.True(session.Series.All(series => series.Trace.Category == "Temperatures"), "Bulk temperature selection must retain its category.");
        TestAssert.Equal(4, session.Series.Count(series => series.Trace.Group == "Device temperatures"));
        AssertSameSamples(session, PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(session)));
    }

    private static void RecordsOnlyMeasuredForegroundFpsAndPreservesGaps()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.AcceptForegroundFrameRate(null, available: true);
        var option = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Single(series => series.Trace.Identity.Metric == SensorMetric.FrameRate);
        TestAssert.True(option.Available, "FPS recording should be selectable before a foreground app starts presenting frames.");
        TestAssert.Equal("FPS", option.Trace.Label);
        TestAssert.Equal("Frame rate", option.Trace.Category);
        TestAssert.Equal("Frame rate", option.Trace.PlotGroup);
        TestAssert.Equal("FPS", option.Trace.Unit);
        recorder.Select(option.Trace.Key, true);
        recorder.Start();
        TestAssert.True(recorder.IsRecordingForegroundFrameRate, "A selected FPS recording needs background polling.");

        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(142, available: true);
        clock.Advance(1);
        recorder.Accept(Frame(clock, 1));
        recorder.SetConfiguration(new ServiceConfiguration());
        recorder.AcceptForegroundFrameRate(144, available: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(null, available: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(null, available: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(150, available: true);

        TestAssert.Equal<double?>(null, recorder.ReadHover(
            recorder.ReadFrame(null, new Dictionary<string, int>()).SessionId, 1, 4).Values[option.Trace.Key]);

        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(null, available: false);
        TestAssert.True(recorder.IsRecordingForegroundFrameRate, "Temporary unavailability must keep polling until the service recovers.");
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(151, available: true);
        recorder.Stop();

        var recording = recorder.CompletedSession();
        TestAssert.Equal(4L, recording.SampleCount);
        PerformanceSample[] expected = [new(1, 142), new(2, 144), new(2, null), new(5, 150), new(5, null), new(7, 151)];
        TestAssert.True(recording.Series.Single().Samples.SequenceEqual(expected),
            "Only measured frame rates should be logged, with gaps for fallback readings and service loss.");
        TestAssert.False(recorder.IsRecordingForegroundFrameRate, "A completed recording does not need FPS polling.");
        AssertSameSamples(recording, PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(recording)));
        AssertSameSamples(recording, PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(recording)));
    }

    private static void RecordsFrameTimesOnlyWhenSelectedAndPreservesCaptureBreaks()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        recorder.Accept(Frame(clock, 1));
        var option = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Single(series => series.Trace.IsFrameTime);
        TestAssert.True(option.Available, "A hardware snapshot should leave Frame time selectable while the frame rate feed is available.");
        TestAssert.False(option.Selected, "Receiving desktop refresh should not enable frame-time capture.");
        TestAssert.Equal<Guid?>(null, recorder.GetFramePacingCapture());

        recorder.Select(option.Trace.Key, true);
        recorder.Start();
        var start = clock.GetUtcNow();
        var capture = recorder.GetFramePacingCapture()!.Value;
        var stream = Guid.NewGuid();
        var instance = Guid.NewGuid();
        clock.Advance(1);
        var firstPage = new FramePacingPage(instance, 1, false,
            [new(stream, [new(start.AddMilliseconds(4), 12), new(start.AddMilliseconds(224), 12)])]);
        recorder.AcceptFramePacing(Guid.NewGuid(), firstPage);
        recorder.AcceptFramePacing(capture, firstPage);
        recorder.AcceptFramePacing(capture, firstPage);
        recorder.Accept(Frame(clock, 2));
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        clock.Advance(1);
        recorder.AcceptFramePacing(capture, new(instance, 2, false,
            [new(stream, [new(start.AddMilliseconds(1200), 10)]),
                new(Guid.NewGuid(), [new(start.AddMilliseconds(1800), 64)])]));
        recorder.StopFramePacingCapture(capture);
        TestAssert.Equal<Guid?>(null, recorder.GetFramePacingCapture());

        var session = recorder.CompletedSession();
        TestAssert.Equal(3L, session.SampleCount);
        PerformanceSample[] expected = [new(0.224, 12), new(1.2, 10), new(1.2, null), new(1.8, 64)];
        TestAssert.True(session.Series.Single().Samples.SequenceEqual(expected),
            "Frame-time capture should leave a gap at the foreground stream change only.");

        recorder.AcceptForegroundFrameRate(null, available: false);
        var disconnected = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Single(series => series.Trace.IsFrameTime);
        TestAssert.False(disconnected.Available, "Losing the frame rate feed should still mark Frame time unavailable.");
        TestAssert.True(disconnected.Selected, "Feed availability should not change the user's selection.");
        AssertSameSamples(session, PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(session)));
        AssertSameSamples(session, PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(session)));
    }

    private static void RecordsDesktopRefreshRateOnItsOwnLine()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        var key = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Single(series => series.Trace.Identity.Metric == SensorMetric.FrameRate).Trace.Key;
        recorder.SelectMany([key], true);
        recorder.Start();
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(144, available: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(143, available: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
        clock.Advance(1);
        recorder.AcceptForegroundFrameRate(null, available: false);
        recorder.Stop();

        var recording = recorder.CompletedSession();
        var foreground = recording.Series.Single(series => !series.Trace.IsDesktopFrameRate);
        var desktop = recording.Series.Single(series => series.Trace.IsDesktopFrameRate);
        TestAssert.Equal("Desktop framerate", desktop.Trace.Label);
        TestAssert.Equal("Hz", desktop.Trace.Unit);
        TestAssert.Equal(foreground.Trace.PlotGroup, desktop.Trace.PlotGroup);
        TestAssert.True(desktop.Samples.SequenceEqual([new(1, 240), new(2, 240), new(2, null), new(5, 240), new(5, null)]),
            "Desktop refresh rate must be recorded only during fallback periods.");
        TestAssert.True(foreground.Samples.SequenceEqual([new(3, 144), new(4, 143), new(4, null)]),
            "Display refresh rate must never be logged as measured FPS.");
        AssertSameSamples(recording, PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(recording)));
        AssertSameSamples(recording, PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(recording)));
        var older = recording with { Series = [foreground with { Trace = foreground.Trace with { Label = "Foreground FPS" } }, desktop] };
        var imported = PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(older));
        TestAssert.Equal("FPS", imported.Series.Single(series => !series.Trace.IsDesktopFrameRate).Trace.Label);

        var fallbackOnly = new PerformanceRecorder(clock);
        fallbackOnly.Import(recording with { Series = [desktop], SampleCount = 3 });
        fallbackOnly.Select(key, false);
        TestAssert.True(fallbackOnly.ReadFrame(null, new Dictionary<string, int>()).Series.All(series => !series.Selected),
            "Imported fallback-only recordings must still be controlled by the FPS checkbox.");
    }

    private static void ClearRemovesSessionDataAndRetainsLiveSelections()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var key = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.First().Trace.Key;
        recorder.Select(key, true);
        recorder.Start();
        recorder.Accept(Frame(clock, 1));
        TestAssert.Throws<InvalidOperationException>(() => recorder.Clear());
        TestAssert.True(recorder.ReadFrame(null, new Dictionary<string, int>()).Recording,
            "Clear must require stopping first.");
        recorder.Stop();
        var session = recorder.CompletedSession();

        recorder.Clear();
        var cleared = recorder.ReadFrame(session.SessionId, new Dictionary<string, int>());
        TestAssert.Equal(0L, cleared.SampleCount);
        TestAssert.Equal(0d, cleared.DurationSeconds);
        TestAssert.Equal<DateTimeOffset?>(null, cleared.StartedAt);
        TestAssert.True(cleared.SessionId != session.SessionId && cleared.Series.All(series => series.Samples.Length == 0),
            "Clear must reset the session and remove every recorded sample.");
        TestAssert.True(cleared.Series.Single(series => series.Trace.Key == key).Selected,
            "Live source selections should remain ready for the next recording.");
        TestAssert.Throws<InvalidOperationException>(() => recorder.CompletedSession());

        recorder.Start();
        recorder.Accept(Frame(clock, 2));
        recorder.Stop();
        TestAssert.Equal(1L, recorder.CompletedSession().SampleCount);
    }

    private static void GpuMetricsRetainSourcesUnitsAndReportedFans()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var frame = Frame(clock, 1);
        var sensors = frame.Sensors.ToList();
        foreach (var plugin in new[] { "asus-astral", "generic-nvidia" })
        {
            sensors.Add(new(new(plugin, "gpu0", SensorComponent.GpuCore, SensorMetric.Clock),
                SensorUnit.Megahertz, 1560, clock.GetUtcNow()));
            sensors.Add(new(new(plugin, "gpu0", SensorComponent.GpuMemory, SensorMetric.Clock),
                SensorUnit.Megahertz, 10000, clock.GetUtcNow()));
            sensors.Add(new(new(plugin, "gpu0", SensorComponent.GpuMemory, SensorMetric.MemoryUsed),
                SensorUnit.Megabytes, 8192, clock.GetUtcNow()));
            sensors.Add(new(new(plugin, "gpu0", SensorComponent.GpuMemory, SensorMetric.MemoryTotal),
                SensorUnit.Megabytes, 32768, clock.GetUtcNow()));
            sensors.Add(new(new(plugin, "gpu0", SensorComponent.GpuFan, SensorMetric.FanSpeed, 1),
                SensorUnit.Rpm, 1600, clock.GetUtcNow()));
        }
        sensors.Add(new(new("generic-nvidia", "gpu0", SensorComponent.GpuFan, SensorMetric.FanSpeed, 2),
            SensorUnit.Rpm, 1450, clock.GetUtcNow()));
        frame = frame with { Sensors = [.. sensors] };
        recorder.Accept(frame);
        var options = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        var gpu = options.Where(series => series.Trace.Category is "GPU metrics" or "Temperatures" or "Fans").ToArray();
        TestAssert.True(gpu.All(series => series.Trace.Source == "ROG Astral"), "One physical Astral must have one source label.");
        TestAssert.True(gpu.Where(series => series.Trace.Identity.Metric == SensorMetric.FanSpeed)
            .All(series => series.Trace.Category == "Fans"), "Each reported fan belongs in Fans.");
        TestAssert.Equal(1, gpu.Count(series => series.Trace.Group == "GPU core clock"));
        TestAssert.Equal(1, gpu.Count(series => series.Trace.Group == "GPU memory clock"));
        TestAssert.True(gpu.All(series => series.Trace.Identity.Metric != SensorMetric.MemoryTotal),
            "VRAM usage should record used GB only.");
        TestAssert.Equal(2, gpu.Count(series => series.Trace.Group == "GPU fan speed"));
        TestAssert.True(gpu.Any(series => series.Trace.Label.EndsWith("Fan 2", StringComparison.Ordinal)),
            "Each reported fan must be independently selectable.");

        recorder.SelectMany(gpu.Select(series => series.Trace.Key), true);
        recorder.Start();
        recorder.Accept(frame);
        recorder.Stop();
        var session = recorder.CompletedSession();
        TestAssert.True(session.Series.Where(series => series.Trace.Group == "VRAM usage")
            .All(series => series.Trace.Unit == "GB" && series.Samples[0].Value == 8),
            "VRAM samples must convert MB to GB once.");
        TestAssert.True(session.Series.Where(series => series.Trace.Group == "GPU core clock")
            .All(series => series.Trace.Unit == "MHz" && series.Samples[0].Value == 1560),
            "Clock values must remain unchanged.");
        TestAssert.Equal<double?>(850, session.Series.Single(series => series.Trace.Group == "GPU core voltage").Samples[0].Value);
        AssertSameSamples(session, PerformanceRecordingFile.Deserialize(PerformanceRecordingFile.Serialize(session)));
        AssertSameSamples(session, PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(session)));
    }

    private static void RestoresLiveSourcesAfterSimulation()
    {
        var clock = new RecordingClock();
        var frame = Frame(clock, 1);
        foreach (var astral in new[] { true, false })
        {
            var recorder = Create(clock);
            var live = astral ? frame : frame with { Sensors = [.. frame.Sensors.Where(reading => reading.Identity.PluginId == "generic-nvidia")] };
            var brand = astral ? "ROG Astral" : "NVIDIA";
            recorder.Accept(live);
            var original = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
            var key = original.First(series => series.Trace.DeviceId == "gpu0").Trace.Key;
            recorder.Select(key, true);

            recorder.SwitchMode("simulation");
            recorder.Accept(live with
            {
                Sensors = [.. live.Sensors, .. live.Sensors.Select(reading => reading with
                {
                    Identity = reading.Identity with { DeviceId = "debug-" + reading.Identity.DeviceId }
                })]
            });
            var simulated = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
            TestAssert.Equal($"{brand} (gpu0)", simulated.Single(series => series.Trace.Key == key).Trace.Source);
            TestAssert.True(simulated.Any(series => series.Trace.Source == $"{brand} (debug-gpu0)"), "The second card must have a distinct label.");

            recorder.SwitchMode("live");
            recorder.Accept(live);
            var restored = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
            TestAssert.Equal(original.Length, restored.Length);
            TestAssert.True(restored.Single(series => series.Trace.Key == key) is { Selected: true, Available: true }, "Keep live selections.");
            TestAssert.True(restored.Where(series => series.Trace.DeviceId == "gpu0").All(series =>
                series.Trace.Source == brand && series.Trace.Label.StartsWith($"{brand} · ", StringComparison.Ordinal)),
                "Single-card source and metric labels must omit device IDs.");
        }
    }

    private static void KeepsSimulatedSamplesOutOfLiveSelectors()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var live = Frame(clock, 1);
        var simulated = live with
        {
            Sensors = [.. live.Sensors.Select(reading => reading with { Identity = reading.Identity with { DeviceId = "debug-card" } })]
        };

        recorder.SwitchMode("simulation");
        recorder.Accept(simulated);
        var pin = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.First(series => series.Trace.Group == "Pin current");
        recorder.Select(pin.Trace.Key, true);
        recorder.Start();
        recorder.Accept(simulated);
        recorder.SwitchMode("live");
        recorder.Accept(live);

        var restored = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        TestAssert.True(restored.Single(series => series.Trace.DeviceId == "debug-card").SelectorTrace is null, "Keep recorded pins off the live selector.");
        TestAssert.True(restored.Any(series => series.Trace.Label == "ROG Astral · P1"), "A recorded card must not affect live pin labels.");
        TestAssert.Equal(pin.Trace.Key, recorder.CompletedSession().Series.Single().Trace.Key);
        recorder.Clear();
        TestAssert.False(recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Any(series => series.Trace.DeviceId == "debug-card"),
            "Clearing the recording should release the remaining simulated traces.");
    }

    private static void RecordsGpuDiagnosticsPerPhysicalCard()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        const string astralPci = "nvidia-pci/01/00/2b8510de/89e31043";

        var nvidiaOnly = Create(clock);
        nvidiaOnly.Accept(Frame(clock, 1) with { Sensors = [Sensor(SensorComponent.GpuCore, SensorMetric.Clock, 2200, astralPci)] });
        TestAssert.Equal("ROG Astral", nvidiaOnly.ReadFrame(null, new Dictionary<string, int>()).Series.Single().Trace.Source);
        recorder.Accept(Snapshot(1));
        var live = recorder.ReadFrame(null, new Dictionary<string, int>());
        TestAssert.Equal("ROG Astral (gpu0)", live.Series.First(series => series.Trace.DeviceId == "gpu0").Trace.Source);
        TestAssert.Equal("NVIDIA (gpu1)", live.Series.Single(series => series.Trace.DeviceId == "gpu1").Trace.Source);
        recorder.SelectMany(live.Series.Select(series => series.Trace.Key), true);
        recorder.Start();
        recorder.Accept(Snapshot(1));
        clock.Advance(2);
        recorder.Accept(Snapshot(4));
        var powerCap = live.Series.Single(series => series.Trace.Identity is { Metric: SensorMetric.ActiveClockReasons, Channel: 4 }).Trace;
        TestAssert.Equal<double?>(0, recorder.ReadHover(recorder.ReadFrame(null, new Dictionary<string, int>()).SessionId, 0, 1.9).Values[powerCap.Key]);
        clock.Advance(1);
        recorder.Accept(Frame(clock, 3));
        recorder.Stop();

        var recorded = recorder.CompletedSession();
        var active = recorded.Series.Single(series => series.Trace.Key == powerCap.Key);
        TestAssert.True(active.Samples.Select(sample => sample.Value).SequenceEqual([0, 1, null]),
            "Unavailable boost flags must create a gap.");
        TestAssert.Equal<double?>(2, recorded.Series.Single(series => series.Trace.Group == "PCIe traffic").Samples[0].Value);
        var loaded = PerformanceRecordingFile.Deserialize(PerformanceHtmlExporter.Export(recorded));
        TestAssert.True(loaded.GpuDetails.Any(detail => detail.Description.Contains("P0, P5")), "GPU capabilities must survive export.");
        AssertSameSamples(recorded, loaded);
        return;

        SensorReading Sensor(SensorComponent component, SensorMetric metric, double value, string device = "gpu0", int? channel = null) =>
            new(new("generic-nvidia", device, component, metric, channel), SensorUnits.For(metric), value, clock.GetUtcNow());

        SensorSnapshot Snapshot(int mask) => Frame(clock, 1) with
        {
            Sensors =
            [
                .. Frame(clock, 1).Sensors,
                Sensor(SensorComponent.GpuCrossbar, SensorMetric.Clock, 2509),
                Sensor(SensorComponent.GpuSystem, SensorMetric.Clock, 2869),
                Sensor(SensorComponent.GpuCrossbar, SensorMetric.Clock, 1100, "gpu1"),
                Sensor(SensorComponent.GpuPcie, SensorMetric.ReceiveThroughput, 2 * 1048576),
                Sensor(SensorComponent.GpuPcie, SensorMetric.MaximumLinkWidth, 16),
                Sensor(SensorComponent.GpuPerformance, SensorMetric.ActiveClockReasons, mask),
                Sensor(SensorComponent.GpuPerformance, SensorMetric.SupportedClockReasons, 5),
                Sensor(SensorComponent.GpuPerformance, SensorMetric.ClockLimitDuration, 21, channel: 4),
                Sensor(SensorComponent.GpuPerformance, SensorMetric.SupportedPerformanceStates, 33),
                Sensor(SensorComponent.GpuPerformance, SensorMetric.PerformanceState, 5),
                Sensor(SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit, 600)
            ]
        };
    }

    private static void BulkSelectionIsScopedAndNotifiesOnce()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var options = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        var pins = options.Where(series => series.Trace.Group == "Pin current").Select(series => series.Trace.Key).ToArray();
        var notifications = 0;
        recorder.Changed += () => notifications++;

        recorder.SelectMany(pins, true);
        TestAssert.Equal(1, notifications);
        var selected = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        TestAssert.True(selected.All(series => series.Selected == pins.Contains(series.Trace.Key)),
            "Category selection must not select unrelated metrics.");
        recorder.SelectMany(pins, true);
        TestAssert.Equal(1, notifications);

        var asus = options.Where(series => series.Trace.Identity.PluginId == "asus-astral").Select(series => series.Trace.Key).ToArray();
        recorder.SelectMany(asus, true);
        TestAssert.True(recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .All(series => series.Selected == (series.Trace.Identity.PluginId == "asus-astral")),
            "Plugin selection must not affect another plugin.");

        recorder.Start();
        recorder.Accept(Frame(clock, 1));
        recorder.SelectMany(asus, false);
        clock.Advance(1);
        recorder.SelectMany(asus, true);
        recorder.Accept(Frame(clock, 2));
        recorder.Stop();
        TestAssert.True(recorder.CompletedSession().Series.All(series => series.Samples.Any(sample => sample.Value is null)),
            "Bulk deselection must preserve recording gaps.");
    }

    private static void MsiSelectorsHideUnusedConnectorsAndKeepRecordedHistory()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);

        recorder.Accept(Snapshot(0, 0.4));
        var sources = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        TestAssert.Equal(6, sources.Count(series => series.Trace.Identity.PluginId == "msi-psu"));
        TestAssert.True(sources.Where(series => series.Trace.Identity.PluginId == "msi-psu")
            .All(series => series.Trace.Identity.ConnectorId == "2"), "Only the loaded connector should be offered.");

        clock.Advance(1);
        recorder.Accept(Snapshot(0, 0));
        TestAssert.Equal(6, recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Count(series => series.Trace.Identity.PluginId == "msi-psu"));

        recorder.Accept(Snapshot(0.5, 0));
        var firstConnector = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Identity.PluginId == "msi-psu").ToArray();
        TestAssert.True(firstConnector.All(series => series.Trace.Identity.ConnectorId == "1"),
            "An unused connector must disappear when another connector is loaded.");
        recorder.SelectMany(firstConnector.Select(series => series.Trace.Key), true);
        recorder.Start();
        recorder.Accept(Snapshot(0.5, 0));
        clock.Advance(1);
        recorder.Accept(Snapshot(0, 0.5));
        TestAssert.True(recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Any(series => series.Trace.Identity is { PluginId: "msi-psu", ConnectorId: "1" }),
            "A previously recorded connector must remain reviewable.");
        recorder.Stop();
        TestAssert.True(recorder.CompletedSession().Series.All(series => series.Samples.Length == 2),
            "Connector filtering must not discard recorded readings.");

        TestAssert.Throws<InvalidOperationException>(() => recorder.Start());
        var secondConnector = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Identity is { PluginId: "msi-psu", ConnectorId: "2" });
        recorder.SelectMany(secondConnector.Select(series => series.Trace.Key), true);
        recorder.Start();
        recorder.Accept(Snapshot(0, 0.5));
        TestAssert.True(recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Identity.PluginId == "msi-psu")
            .All(series => series.Trace.Identity.ConnectorId == "2"),
            "A new session must not silently select an unused connector from an earlier recording.");
        recorder.Stop();
        return;

        SensorSnapshot Snapshot(double first, double second)
        {
            var frame = Frame(clock, 1);
            var msi = new List<SensorReading>();
            foreach (var (connector, current) in new[] { ("1", first), ("2", second) })
            {
                for (var pin = 1; pin <= 6; pin++)
                {
                    msi.Add(new(new("msi-psu", "psu", SensorComponent.PsuPin, SensorMetric.Current, pin, connector),
                        SensorUnit.Amperes, current, clock.GetUtcNow()));
                }
            }

            return frame with
            {
                Sensors = [.. frame.Sensors, .. msi],
                Plugins = [.. frame.Plugins, new("msi-psu", PluginState.Ready, clock.GetUtcNow(), null)]
            };
        }
    }

    private static void DisplayFramesBoundMemoryAndKeepExactHoverAndExport()
    {
        var recorder = Create(new RecordingClock());
        var original = Fixture();
        var samples = Enumerable.Range(0, 20_000)
            .Select(index => new PerformanceSample(index / 100d, index == 12345 ? 999 : index % 17)).ToArray();
        samples[10_000] = new(100, null);
        var series = original.Series[0] with { Selected = true, Count = samples.Length, Samples = samples };
        recorder.Import(original with { Series = [series], DurationSeconds = 200, SampleCount = samples.Length - 1 });

        var shown = recorder.ReadDisplayFrame(new(0, 200, 200, Follow: false, Keys: [series.Trace.Key]));
        var points = shown.Series.Single().Samples;
        TestAssert.True(shown.DisplayOnly, "A display frame is separate from export data.");
        TestAssert.Throws<InvalidDataException>(() => PerformanceRecordingFile.Validate(shown));
        TestAssert.Throws<ArgumentException>(() => PerformanceHtmlExporter.Export(shown));
        TestAssert.True(points.Length < 2000, "Rendering memory must be bounded by screen width.");
        TestAssert.True(points.Any(point => point.Value == 999), "Reduction must preserve spikes.");
        TestAssert.True(points.Any(point => point.Value is null), "Reduction must preserve disconnections.");
        TestAssert.True(points.Zip(points.Skip(1)).All(pair => pair.First.Seconds <= pair.Second.Seconds),
            "Reduced samples must retain chronological order.");

        var hover = recorder.ReadHover(shown.SessionId, 1, 123.45);
        TestAssert.Equal<double?>(999, hover.Values[series.Trace.Key]);
        TestAssert.Equal<double?>(null, recorder.ReadHover(shown.SessionId, 2, 100).Values[series.Trace.Key]);
        TestAssert.Equal(0, recorder.ReadHover("old-session", 3, 123.45).Values.Count);
        TestAssert.Equal(samples.Length, recorder.CompletedSession().Series.Single().Samples.Length);

        var empty = recorder.ReadDisplayFrame(new(Keys: []));
        TestAssert.True(empty.Series.All(item => item.Samples.Length == 0), "Offscreen charts need metadata only.");
        var zoomed = recorder.ReadDisplayFrame(new(120, 125, 200, Follow: false, Keys: [series.Trace.Key]));
        TestAssert.True(zoomed.Series.Single().Samples.Length < 600, "A zoomed view must not transfer the entire session.");

        var same = recorder.ReadDisplayFrame(new(120, 125, 200, Follow: false, Keys: [series.Trace.Key]));
        TestAssert.True(ReferenceEquals(zoomed.Series[0].Samples, same.Series[0].Samples),
            "Unchanged view data must reuse the cached projection.");
    }

    private static void HiddenPinUpdatesPreservePeaksAndRefreshOnReturn()
    {
        var pin = new RTXLens.Presentation.Telemetry.PinViewModel(1);
        var notifications = 0;
        pin.PropertyChanged += (_, _) => notifications++;
        pin.Update(8, 12, 96, Presentation.Telemetry.PinMetric.Current, 9.2, true, true,
            notifyChanges: false);
        TestAssert.Equal(0, notifications);
        TestAssert.Equal<double?>(8, pin.Current);

        pin.Update(1, 12, 12, Presentation.Telemetry.PinMetric.Current, 9.2, true, true);
        TestAssert.True(notifications > 0, "Returning to a page must refresh bindings.");
        TestAssert.True(pin.ShowPeak && pin.PeakTop < pin.BarTop, "Background updates must preserve peak history.");
    }

    private static void RecordsMultipleSourcesWithoutFallbackOrDuplicateSamples()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var start = Frame(clock, 1);
        recorder.Accept(start);
        var keys = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Group == "Connector power").Select(series => series.Trace.Key).ToArray();
        TestAssert.Equal(2, keys.Length);
        foreach (var key in keys)
        {
            recorder.Select(key, true);
        }

        recorder.Start();
        recorder.Accept(start);
        recorder.Accept(start);
        clock.Advance(1);
        recorder.Accept(Frame(clock, 2));
        recorder.Stop();

        var session = recorder.CompletedSession();
        TestAssert.Equal(2, session.Series.Length);
        TestAssert.Equal(4L, session.SampleCount);
        TestAssert.True(session.Series.All(series => series.Samples.Length == 2), "The two power sources must stay independent and deduplicate timestamps.");
        TestAssert.True(session.Series[0].Trace.Color != session.Series[1].Trace.Color, "Each source needs its own color.");

        var cursors = new Dictionary<string, int>();
        recorder.ReadFrame(null, cursors);
        var next = recorder.ReadFrame(session.SessionId, cursors);
        TestAssert.True(next.Series.All(series => series.Samples.Length == 0), "Incremental frames must not resend captured points.");
    }

    private static void SelectionChangesRetainPreviousSamplesAndCreateGaps()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var options = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        var power = options.First(series => series.Trace.Group == "Connector power").Trace.Key;
        var voltage = options.Single(series => series.Trace.Group == "GPU core voltage").Trace.Key;
        recorder.Select(power, true);
        recorder.Start();
        recorder.Accept(Frame(clock, 1));

        clock.Advance(1);
        recorder.Select(power, false);
        recorder.Select(voltage, true);
        recorder.Accept(Frame(clock, 2));
        clock.Advance(1);
        recorder.Select(power, true);
        recorder.Accept(Frame(clock, 3));
        recorder.Stop();

        var session = recorder.CompletedSession();
        var powerSamples = session.Series.Single(series => series.Trace.Key == power).Samples;
        TestAssert.Equal(3, powerSamples.Length);
        TestAssert.Equal<double?>(null, powerSamples[1].Value);
        var voltageSamples = session.Series.Single(series => series.Trace.Key == voltage).Samples;
        TestAssert.Equal(1d, voltageSamples[0].Seconds);
        TestAssert.Equal<double?>(850, voltageSamples[0].Value);

        recorder.Select(power, false);
        TestAssert.Equal(3, recorder.CompletedSession().Series.Single(series => series.Trace.Key == power).Samples.Length);
    }

    private static void DisconnectsStaleReadingsAndModeChangesBreakTheTrace()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var key = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .First(series => series.Trace.Group == "Connector power").Trace.Key;
        recorder.Select(key, true);
        recorder.Start();
        recorder.Accept(Frame(clock, 1));
        recorder.MarkDisconnected();
        clock.Advance(1);
        recorder.Accept(Frame(clock, 2));
        clock.Advance(6);
        recorder.Accept(Frame(clock, 3, oldBySeconds: 6));
        var unavailable = recorder.ReadFrame(null, new Dictionary<string, int>());
        TestAssert.False(unavailable.Series.Single(series => series.Trace.Key == key).Available, "Expired readings must be unavailable.");
        TestAssert.Equal(2, unavailable.Series.Single(series => series.Trace.Key == key).Samples.Count(sample => sample.Value is null));

        recorder.SwitchMode("simulation");
        var stopped = recorder.CompletedSession();
        TestAssert.False(stopped.Recording, "A mode change must finish the session.");
        TestAssert.True(stopped.Status.Contains("mode changed"), "The stop reason must explain a mode change.");
        recorder.Accept(Frame(clock, 4));
        TestAssert.Equal(2L, recorder.CompletedSession().SampleCount);
    }

    private static void StopsAtTheMemoryLimitAndExportsAllCapturedTraces()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock, maximumSamples: 2);
        recorder.Accept(Frame(clock, 1));
        var key = recorder.ReadFrame(null, new Dictionary<string, int>()).Series.First().Trace.Key;
        recorder.Select(key, true);
        recorder.Start();
        recorder.Accept(Frame(clock, 1));
        clock.Advance(1);
        recorder.Accept(Frame(clock, 2));
        clock.Advance(1);
        recorder.Accept(Frame(clock, 3));
        var session = recorder.CompletedSession();
        TestAssert.Equal(2L, session.SampleCount);
        TestAssert.False(session.Recording, "A full session must finish without discarding samples.");
        TestAssert.True(session.Status.Contains("storage limit"), "The limit must be visible to the user.");

        recorder.Select(key, false);
        TestAssert.Equal(1, recorder.CompletedSession().Series.Length);
        recorder.Select(key, true);
        recorder.Start();
        TestAssert.Equal(0L, recorder.ReadFrame(null, new Dictionary<string, int>()).SampleCount);
    }

    private static void DiscoversOnlySupportedMetricUnitsAndUniqueColors()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        var frame = Frame(clock, 1);
        var current = new SensorIdentity("msi-psu", "psu0", SensorComponent.PsuPin, SensorMetric.Current, 1, "2");
        recorder.Accept(frame with
        {
            Plugins = [.. frame.Plugins, new PluginHealth("msi-psu", PluginState.Ready, clock.GetUtcNow(), null)],
            Sensors =
            [
                .. frame.Sensors,
                new(current, SensorUnit.Amperes, 2, clock.GetUtcNow()),
                new(current with { Metric = SensorMetric.FanSpeed }, SensorUnit.Rpm, 500, clock.GetUtcNow()),
                new(current with { Channel = 2 }, SensorUnit.Volts, 12, clock.GetUtcNow())
            ]
        });

        var series = recorder.ReadFrame(null, new Dictionary<string, int>()).Series;
        TestAssert.Equal(1, series.Count(item => item.Trace.Identity.PluginId == "msi-psu"));
        TestAssert.True(series.Single(item => item.Trace.Identity.PluginId == "msi-psu").Trace.Label.Contains("Connector 2"), "PSU connectors must be labeled.");
        TestAssert.Equal(series.Length, series.Select(item => item.Trace.Color).Distinct().Count());
    }

    private static void ExportsOfflineHtmlWithSafeEmbeddedData()
    {
        var session = Fixture();
        var malicious = session.Series[0].Trace with { Label = "</script><script>alert(1)</script>" };
        session = session with { Series = [session.Series[0] with { Trace = malicious }, .. session.Series.Skip(1)] };
        var html = PerformanceHtmlExporter.Export(session);

        TestAssert.False(html.Contains(malicious.Label), "Sensor labels must never terminate the JSON script element.");
        TestAssert.True(html.Contains("\\u003C/script"), "HTML-sensitive characters should be JSON escaped.");
        TestAssert.False(html.Contains("src=\"http"), "The HTML must work offline.");
        TestAssert.True(html.Contains("window-label"), "The exported chart must include its time navigation controls.");
        TestAssert.Throws<ArgumentException>(() => PerformanceHtmlExporter.Export(session with { Recording = true }));
    }

    private static void ImportsRecordingFilesAndEarlierHtmlExports()
    {
        var original = Fixture();
        var dataFile = PerformanceRecordingFile.Serialize(original);
        var imported = PerformanceRecordingFile.Deserialize(dataFile);
        AssertSameSamples(original, imported);

        var html = PerformanceHtmlExporter.Export(original);
        AssertSameSamples(original, PerformanceRecordingFile.Deserialize(html));

        var legacyJson = System.Text.Json.JsonSerializer.Serialize(original,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        var earlierHtml = "<html><script id='session-data' type='application/json'>" + legacyJson + "</script></html>";
        AssertSameSamples(original, PerformanceRecordingFile.Deserialize(earlierHtml));
        TestAssert.True(dataFile.Contains("\"schemaVersion\":1"), "The recording data file needs an explicit format version.");
    }

    private static void RejectsInvalidImportsWithoutChangingTheCurrentSession()
    {
        var original = Fixture();
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Import(original);
        TestAssert.Throws<InvalidDataException>(() => PerformanceRecordingFile.Deserialize("{}"));
        TestAssert.Throws<InvalidDataException>(() => PerformanceRecordingFile.Deserialize("<html>No recording</html>"));
        var unsupported = PerformanceRecordingFile.Serialize(original).Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
        TestAssert.Throws<InvalidDataException>(() => PerformanceRecordingFile.Deserialize(unsupported));

        var duplicate = original with { Series = [original.Series[0], original.Series[0]] };
        TestAssert.Throws<InvalidDataException>(() => recorder.Import(duplicate));
        var series = original.Series[0];
        var backwards = original with { Series = [series with { Samples = [new(2, 1), new(1, 2)], Count = 2 }], SampleCount = 2 };
        TestAssert.Throws<InvalidDataException>(() => recorder.Import(backwards));

        AssertSameSamples(original, recorder.CompletedSession());
    }

    private static void ImportedSessionsPreserveGapsAndLiveSourceAvailability()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var imported = Fixture();
        recorder.Import(imported);
        AssertSameSamples(imported, recorder.CompletedSession());
        var options = recorder.ReadFrame(null, new Dictionary<string, int>());
        TestAssert.True(options.Series.All(series => series.Available), "Local reporting sources should remain available after importing their history.");
        recorder.Start();
        TestAssert.Throws<InvalidOperationException>(() => recorder.Import(imported));
        recorder.Accept(Frame(clock, 1));
        recorder.Stop();
        TestAssert.Equal(10L, recorder.CompletedSession().SampleCount);
    }

    private static void DisabledPluginsDisappearAndReturnWithoutLosingRecordedSamples()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        var powers = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Where(series => series.Trace.Group == "Connector power").ToArray();
        foreach (var series in powers)
        {
            recorder.Select(series.Trace.Key, true);
        }

        recorder.Start();
        recorder.Accept(Frame(clock, 1));
        var cursors = new Dictionary<string, int>();
        var initial = recorder.ReadFrame(null, cursors);
        var astralKey = powers.Single(series => series.Trace.Identity.PluginId == "asus-astral").Trace.Key;
        var configuration = new ServiceConfiguration
        {
            Plugins = new Dictionary<string, PluginSettings>
            {
                ["asus-astral"] = new() { Enabled = false },
                ["wireview-pro2"] = new(),
                ["generic-nvidia"] = new(),
                ["msi-psu"] = new()
            }
        };

        recorder.SetConfiguration(configuration);
        var hidden = recorder.ReadFrame(initial.SessionId, cursors);
        TestAssert.False(hidden.Series.Any(series => series.Trace.Identity.PluginId == "asus-astral"),
            "Disabling a plugin must immediately remove its sources from the live chart.");
        TestAssert.False(cursors.ContainsKey(astralKey), "Restoring a hidden trace must send its complete history.");
        clock.Advance(1);
        recorder.Accept(Frame(clock, 2));
        recorder.Stop();
        var completed = recorder.CompletedSession();
        TestAssert.Equal(3L, completed.SampleCount);
        TestAssert.True(completed.Series.Any(series => series.Trace.Key == astralKey),
            "Captured readings must remain in the saved session after disabling their plugin.");

        configuration.Plugins["asus-astral"] = new();
        recorder.SetConfiguration(configuration);
        var restored = recorder.ReadFrame(initial.SessionId, cursors).Series.Single(series => series.Trace.Key == astralKey);
        TestAssert.Equal(0, restored.Offset);
        TestAssert.True(restored.Samples.Any(sample => sample.Value is not null), "Re-enabling a plugin must restore its captured history.");

        configuration.Plugins["asus-astral"] = new() { Enabled = false };
        recorder.SetConfiguration(configuration);
        recorder.Import(completed);
        TestAssert.True(recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Any(series => series.Trace.Key == astralKey),
            "An imported recording must remain reviewable independently of the machine's live plugin settings.");

        configuration.Plugins["generic-nvidia"] = new() { Enabled = false };
        recorder.SetConfiguration(configuration);
        TestAssert.False(recorder.ReadFrame(null, new Dictionary<string, int>()).Series.Any(series => series.Trace.Identity.PluginId == "generic-nvidia"),
            "Disabling a live source outside the imported recording must still hide that source.");
    }

    private static void AssertSameSamples(PerformanceChartFrame expected, PerformanceChartFrame actual)
    {
        TestAssert.Equal(expected.StartedAt, actual.StartedAt);
        TestAssert.Equal(expected.DurationSeconds, actual.DurationSeconds);
        TestAssert.Equal(expected.SampleCount, actual.SampleCount);
        TestAssert.Equal(expected.Series.Length, actual.Series.Length);
        for (var index = 0; index < expected.Series.Length; index++)
        {
            TestAssert.Equal(expected.Series[index].Trace, actual.Series[index].Trace);
            TestAssert.Equal(expected.Series[index].Selected, actual.Series[index].Selected);
            TestAssert.True(expected.Series[index].Samples.SequenceEqual(actual.Series[index].Samples), "Import must retain every recorded value and gap.");
        }
    }

    internal static PerformanceChartFrame Fixture()
    {
        var clock = new RecordingClock();
        var recorder = Create(clock);
        recorder.Accept(Frame(clock, 1));
        foreach (var option in recorder.ReadFrame(null, new Dictionary<string, int>()).Series)
        {
            recorder.Select(option.Trace.Key, true);
        }

        recorder.Start();
        for (var index = 0; index <= 120; index++)
        {
            if (index == 50)
            {
                recorder.MarkDisconnected();
            }

            recorder.Accept(Frame(clock, index));
            clock.Advance(1);
        }

        recorder.Stop();
        return recorder.CompletedSession();
    }

    private static PerformanceRecorder Create(RecordingClock clock, int maximumSamples = 2_000_000)
    {
        var recorder = new PerformanceRecorder(clock, maximumSamples);
        recorder.SetConfiguration(new ServiceConfiguration
        {
            Plugins = new Dictionary<string, PluginSettings>
            {
                ["asus-astral"] = new(),
                ["wireview-pro2"] = new(),
                ["generic-nvidia"] = new(),
                ["msi-psu"] = new()
            }
        });
        return recorder;
    }

    private static SensorSnapshot Frame(RecordingClock clock, int sequence, int oldBySeconds = 0)
    {
        var now = clock.GetUtcNow();
        var observedAt = now.AddSeconds(-oldBySeconds);
        var sensors = new List<SensorReading>
        {
            new(new("asus-astral", "gpu0", SensorComponent.GpuConnector, SensorMetric.Power, 1), SensorUnit.Watts, 100 + sequence, observedAt),
            new(new("wireview-pro2", "com3", SensorComponent.GpuConnector, SensorMetric.Power, 1), SensorUnit.Watts, 110 + sequence, observedAt),
            new(new("generic-nvidia", "gpu0", SensorComponent.GpuCore, SensorMetric.Voltage), SensorUnit.Volts, 0.85, observedAt),
            new(new("generic-nvidia", "gpu0", SensorComponent.GpuCore, SensorMetric.Temperature), SensorUnit.Celsius, 40 + (sequence / 10d), observedAt)
        };
        for (var pin = 1; pin <= 6; pin++)
        {
            sensors.Add(new(new("asus-astral", "gpu0", SensorComponent.GpuPin, SensorMetric.Current, pin), SensorUnit.Amperes, 1 + (pin / 10d) + (sequence / 100d), observedAt));
        }

        return new(1, sequence, now, [.. sensors],
            [.. new[] { "asus-astral", "wireview-pro2", "generic-nvidia" }
                .Select(plugin => new PluginHealth(plugin, PluginState.Ready, observedAt, null))], []);
    }

    private sealed class RecordingClock : TimeProvider
    {
        private readonly DateTimeOffset _start = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        private long _ticks;

        public override DateTimeOffset GetUtcNow() => _start.AddTicks(_ticks);
        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(int seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }
}
