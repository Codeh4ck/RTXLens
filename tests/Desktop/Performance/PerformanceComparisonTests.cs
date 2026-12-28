using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Performance.Comparison;
using RTXLens.Tests.Infrastructure;

namespace RTXLens.UI.Tests.Performance;

internal static class PerformanceComparisonTests
{
    internal static void Run(TestRunner runner)
    {
        runner.Run(WeightsOnlySharedIntervalsAndPreservesGaps);
        runner.Run(MatchesMetricsWithoutGuessingDevicesOrPowerSources);
        runner.Run(AlignsUnequalRunsAndReversesDeltasWhenSwapped);
        runner.Run(UsesJointCoverageForEfficiency);
        runner.Run(ComparesPinsAndFindsMeasuredFpsDips);
        runner.Run(MeasuresOnlyCapturedFramesInTheAlignedRange);
        runner.Run(ThinsLongPlotsWithoutHidingSpikesAndGaps);
    }

    private static void WeightsOnlySharedIntervalsAndPreservesGaps()
    {
        var series = BoardPower(0, 0) with { Samples = [new(0, 0), new(4, 4), new(4, null), new(8, 8), new(10, 10)] };
        var baseline = new ComparisonSignal(series, 0);
        var comparison = new ComparisonSignal(BoardPower(10, 10), 0);
        var range = new ComparisonInterval(0, 10);
        var result = ComparisonAnalysis.Measure(baseline, comparison, range);
        CloseTo(6, result.Average.CoveredSeconds);
        CloseTo(26d / 6, result.Average.Baseline);
        CloseTo(10, result.Average.Comparison);
        CloseTo(10, result.Peak.Baseline);
        CloseTo(26, result.Integral.Baseline);
        TestAssert.Equal<double?>(null, baseline.ValueAt(5));
        TestAssert.Equal<double?>(null, baseline.ValueAt(11));

        var threshold = ComparisonAnalysis.TimeBeyond(baseline, comparison, range, 2, above: true);
        CloseTo(4, threshold.Baseline);
        CloseTo(6, threshold.Comparison);
        var difference = ComparisonAnalysis.Difference(baseline, comparison, range).ToArray();
        TestAssert.True(difference.Contains(new PerformanceSample(4, null)), "The difference must break at missing readings.");
        TestAssert.True(difference.Contains(new PerformanceSample(8, 2)), "The difference must resume after the gap.");
    }

    private static void MatchesMetricsWithoutGuessingDevicesOrPowerSources()
    {
        var baseline = Fixture();
        var comparison = Fixture(comparison: true);
        var anotherGpu = Series(SensorComponent.GpuBoard, SensorMetric.Power, "other-gpu", [new(0, 30), new(10, 45)]);
        var connector = Series(SensorComponent.GpuConnector, SensorMetric.Power, "gpu", [new(0, 280), new(10, 380)]);
        baseline = baseline with { Series = [.. baseline.Series, anotherGpu, connector] };
        comparison = comparison with { Series = [.. comparison.Series.Where(item => item.Trace.Identity.Metric != SensorMetric.FrameRate)] };
        var metrics = new RecordingComparison(baseline, comparison).Metrics();
        var board = metrics.Single(item => item.Metric.Component == SensorComponent.GpuBoard);
        TestAssert.Equal(2, board.Baseline.Length);
        TestAssert.Equal<PerformanceSeries?>(null, board.DefaultPair().Baseline);
        TestAssert.False(metrics.Single(item => item.Metric.Component == SensorComponent.GpuConnector).CanPair,
            "Connector watts must not match GPU board watts.");
        TestAssert.False(metrics.Single(item => item.Metric.Metric == SensorMetric.FrameRate).CanPair,
            "Older recordings without FPS must keep their other matches.");

        var msiLeft = Series(SensorComponent.PsuPin, SensorMetric.Current, "psu", [new(0, 2), new(10, 3)], 1, "1");
        var msiRight = Series(SensorComponent.PsuPin, SensorMetric.Current, "psu", [new(0, 4), new(10, 6)], 1, "2");
        var differentConnectors = new RecordingComparison(Build([msiLeft]), Build([msiRight])).Metrics().Single();
        TestAssert.True(differentConnectors.CanPair, "Users should be able to explicitly pair different connector slots.");
        TestAssert.Equal<PerformanceSeries?>(null, differentConnectors.DefaultPair().Baseline);
    }

    private static void AlignsUnequalRunsAndReversesDeltasWhenSwapped()
    {
        var runs = new RecordingComparison(Fixture(), Fixture(true) with { DurationSeconds = 12 }, 2, 4);
        TestAssert.Equal(new ComparisonInterval(-4, 8), runs.Extent);
        TestAssert.Equal(new ComparisonInterval(-2, 8), runs.Overlap);
        var baseline = new ComparisonSignal(BoardPower(450, 450), 2);
        var comparison = new ComparisonSignal(BoardPower(380, 380), 4);
        var forward = ComparisonAnalysis.Measure(baseline, comparison, runs.Overlap);
        var reverse = ComparisonAnalysis.Measure(comparison, baseline, runs.Overlap);
        CloseTo(8, forward.Average.CoveredSeconds);
        CloseTo(-70, forward.Average.Comparison - forward.Average.Baseline);
        CloseTo(70, reverse.Average.Comparison - reverse.Average.Baseline);
        var noOverlap = ComparisonAnalysis.Measure(baseline, comparison with { Anchor = 20 }, new(-20, 10));
        TestAssert.Equal<double?>(null, noOverlap.Average.Baseline);
        CloseTo(0, noOverlap.Average.CoveredSeconds);
    }

    private static void UsesJointCoverageForEfficiency()
    {
        var fpsA = Series(SensorComponent.Desktop, SensorMetric.FrameRate, "desktop", [new(0, 144), new(10, 144)]);
        var fpsB = Series(SensorComponent.Desktop, SensorMetric.FrameRate, "desktop",
            [new(0, 142), new(3, 142), new(3, null), new(7, 142), new(10, 142)]);
        var values = ComparisonAnalysis.Efficiency(new(fpsA, 0), new(fpsB, 0),
            new(BoardPower(450, 450), 0), new(BoardPower(380, 380), 0), new(0, 10));
        CloseTo(6, values.CoveredSeconds);
        CloseTo(144d / 450, values.Baseline);
        CloseTo(142d / 380, values.Comparison);
        var same = ComparisonAnalysis.Difference(new(fpsA, 0), new(fpsA, 0), new(0, 10)).ToArray();
        TestAssert.True(same.Length > 0 && same.All(point => point.Value == 0), "Comparing a run to itself must give zero.");
    }

    private static void ComparesPinsAndFindsMeasuredFpsDips()
    {
        var baseline = Fixture();
        var comparison = Fixture(true);
        var leftPins = RecordingComparison.PinConnectors(baseline).Single();
        var rightPins = RecordingComparison.PinConnectors(comparison).Single();
        var pins = ComparisonAnalysis.MeasurePins(leftPins, 0, rightPins, 0, new(0, 10));
        TestAssert.Equal(6, pins.Rows.Length);
        CloseTo(10, pins.PeakSpread.CoveredSeconds);
        CloseTo(5, pins.PeakSpread.Baseline);
        CloseTo(2.5, pins.PeakSpread.Comparison);
        CloseTo(3.5, pins.Rows[0].Statistics.Average.Baseline);

        var missing = ComparisonAnalysis.MeasurePins(leftPins with { Pins = leftPins.Pins[..5] }, 0, rightPins, 0, new(0, 10));
        TestAssert.Equal<double?>(null, missing.PeakSpread.Baseline);
        TestAssert.Equal(5, missing.Rows.Length);

        var fps = comparison.Series.Single(series => series.Trace.Identity.Metric == SensorMetric.FrameRate);
        var dips = ComparisonAnalysis.FindDips(new(fps, 0), new(0, 10));
        var dip = dips.Single();
        CloseTo(4, dip.Time);
        CloseTo(18, dip.Drop);
    }

    private static void ThinsLongPlotsWithoutHidingSpikesAndGaps()
    {
        var range = new ComparisonInterval(0, 20_000);
        var points = Enumerable.Range(0, 20_001).Select(index => new PerformanceSample(index,
            index == 5423 ? null : index == 17042 ? 999 : 20));
        var output = ComparisonPlotSamples.Reduce(points, range, 600, CancellationToken.None);
        TestAssert.True(output.Length < 5000 && output.Any(sample => sample.Value == 999)
            && output.Any(sample => sample.Value is null), "Viewport reduction must keep peaks and nulls.");
    }

    private static void MeasuresOnlyCapturedFramesInTheAlignedRange()
    {
        var series = Series(SensorComponent.Desktop, SensorMetric.FrameTime, "desktop",
            [new(0.1, 200), new(1, 8), new(1.05, 16), new(1.06, 16), new(1.06, null),
                new(2, 64), new(2.1, 12), new(3, 300)]);
        var signal = new ComparisonSignal(series, 1);
        var summary = FramePacingAnalysis.Measure(signal, new(0, 1.1), 16);

        TestAssert.Equal(5, summary.Frames);
        TestAssert.Equal(1, summary.SlowCount);
        CloseTo(16, summary.Median);
        CloseTo(64, summary.P99);
        CloseTo(64, summary.Longest);
        TestAssert.Equal(new PerformanceSample(1, 64), summary.Slowest.Single());
        TestAssert.Equal<PerformanceSample?>(null, signal.RecordedFrameAt(0.5));
        TestAssert.Equal<double?>(12d, signal.RecordedFrameAt(1.09)!.Value.Value);
        TestAssert.Equal(0, FramePacingAnalysis.Measure(new ComparisonSignal(Fixture().Series[0], 0), new(0, 10), 16).Frames);
    }

    internal static PerformanceChartFrame PacingFixture(bool comparison)
    {
        var frame = Fixture(comparison);
        var timing = Series(SensorComponent.Desktop, SensorMetric.FrameTime, "desktop", comparison
            ? [new(0.2, 8.2), new(0.3, 8.2), new(4, 64), new(4.01, 10)]
            : [new(0.2, 8), new(0.3, 8), new(4, 15), new(4.01, 10)]);
        return frame with { Series = [.. frame.Series, timing], SampleCount = frame.SampleCount + timing.Count };
    }

    internal static PerformanceChartFrame Fixture(bool comparison = false)
    {
        var fps = Series(SensorComponent.Desktop, SensorMetric.FrameRate, "desktop", comparison
            ? [new(0, 142), new(4, 124), new(5, null), new(7, 142), new(10, 142)]
            : [new(0, 144), new(5, 144), new(10, 144)]);
        return Build([fps, BoardPower(comparison ? 380 : 450, comparison ? 380 : 450),
            Series(SensorComponent.GpuCore, SensorMetric.Temperature, "gpu", [new(0, 50), new(10, comparison ? 65 : 75)]),
            .. Enumerable.Range(1, 6).Select(pin =>
                Series(SensorComponent.GpuPin, SensorMetric.Current, "connector", [new(0, 3),
                    new(10, 3 + (pin * (comparison ? 0.5 : 1)))], pin))]);
    }

    private static PerformanceChartFrame Build(PerformanceSeries[] series) =>
        new("fixture", new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero), 10, false,
            series.Sum(item => item.Samples.Count(point => point.Value.HasValue)),
            "Recording complete.", series);

    private static PerformanceSeries BoardPower(double start, double end) =>
        Series(SensorComponent.GpuBoard, SensorMetric.Power, "gpu", [new(0, start), new(10, end)]);

    private static PerformanceSeries Series(SensorComponent component, SensorMetric metric, string device, PerformanceSample[] samples,
        int? channel = null, string? connector = null)
    {
        var source = component switch
        {
            SensorComponent.Desktop => "Windows",
            SensorComponent.GpuPin => "ROG Astral",
            SensorComponent.PsuPin => "MSI PSU",
            _ => "NVIDIA"
        };
        var plugin = component switch
        {
            SensorComponent.Desktop => "foreground-fps",
            SensorComponent.GpuPin => "asus-astral",
            SensorComponent.PsuPin => "msi-psu",
            _ => "generic-nvidia"
        };
        var identity = new SensorIdentity(plugin, device, component, metric, channel, connector);
        var trace = PerformanceTrace.Create(new(identity, SensorUnits.For(metric), 0, DateTimeOffset.UnixEpoch), source, 0)!;
        return new(trace, true, true, 0, samples.Length, samples);
    }

    private static void CloseTo(double expected, double? actual) =>
        TestAssert.True(actual is { } value && Math.Abs(expected - value) < 1e-8, $"Expected {expected}, got {actual}.");
}
