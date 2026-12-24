using RTXLens.Contracts.Enums;

namespace RTXLens.Presentation.Performance.Comparison;

public sealed record RecordingComparison(PerformanceChartFrame Baseline, PerformanceChartFrame Comparison, double BaselineAnchor = 0, double ComparisonAnchor = 0)
{
    private ComparisonInterval BaselineRange => new(-BaselineAnchor, Baseline.DurationSeconds - BaselineAnchor);
    private ComparisonInterval ComparisonRange => new(-ComparisonAnchor, Comparison.DurationSeconds - ComparisonAnchor);

    public ComparisonInterval Overlap => BaselineRange.Intersect(ComparisonRange);
    public ComparisonInterval Extent => new(Math.Min(BaselineRange.Start, ComparisonRange.Start), Math.Max(BaselineRange.End, ComparisonRange.End));

    public static PerformanceChartFrame ForGpu(PerformanceChartFrame frame, string? gpuId)
    {
        if (gpuId is null)
        {
            return frame;
        }

        var series = frame.Series.Where(item => item.Trace.GpuId == gpuId || item.Trace.UsesFrameRateFeed).ToArray();
        var devices = series.Select(item => item.Trace.DeviceId).ToHashSet();

        return frame with
        {
            Series = series, SampleCount = series.Sum(item => (long)item.Count),
            GpuDetails = [.. frame.GpuDetails.Where(item => devices.Contains(item.DeviceId))]
        };
    }

    public static bool SameSource(PerformanceTrace left, PerformanceTrace right) =>
        left.Identity.PluginId == right.Identity.PluginId && left.Identity.ConnectorId == right.Identity.ConnectorId
        && left.HardwareId is not null && left.HardwareId == right.HardwareId
        && (left.GpuId is null || right.GpuId is null || left.GpuId == right.GpuId);

    public MetricChoice[] Metrics()
    {
        var comparison = Comparison.Series.Where(series => series.Count > 0).ToLookup(series => ComparisonMetric.From(series.Trace));
        var baseline = Baseline.Series.Where(series => series.Count > 0).ToLookup(series => ComparisonMetric.From(series.Trace));

        return
        [
            .. baseline
                .Select(group => group.Key)
                .Concat(comparison.Select(group => group.Key))
                .Distinct()
                .Select(key => new MetricChoice(key, [.. baseline[key]], [.. comparison[key]]))
        ];
    }

    public sealed record MetricChoice(ComparisonMetric Metric, PerformanceSeries[] Baseline, PerformanceSeries[] Comparison)
    {
        public string Name => ComparisonMetric.Name((Baseline.FirstOrDefault() ?? Comparison[0]).Trace);
        public string Category => (Baseline.FirstOrDefault() ?? Comparison[0]).Trace.Category;
        public bool CanPair => Baseline.Length > 0 && Comparison.Length > 0;

        public (PerformanceSeries? Baseline, PerformanceSeries? Comparison) DefaultPair()
        {
            if (Baseline.Length > 1 || Comparison.Length > 1)
            {
                var matches = (from left in Baseline
                               from right in Comparison
                               where SameSource(left.Trace, right.Trace)
                               select (left, right))
                    .Take(2)
                    .ToArray();

                if (matches is [var match])
                {
                    return match;
                }
            }

            var baseline = Baseline.Length == 1 ? Baseline[0] : null;
            var comparison = Comparison.Length == 1 ? Comparison[0] : null;

            if (baseline?.Trace.Identity.ConnectorId is { } baselineConnector
                && comparison?.Trace.Identity.ConnectorId is { } comparisonConnector
                && !StringComparer.Ordinal.Equals(baselineConnector, comparisonConnector))
            {
                return (null, null);
            }

            return (baseline, comparison);
        }
    }

    public static PinConnector[] PinConnectors(PerformanceChartFrame frame) =>
    [
        ..
        frame.Series
            .Where(series => series is
            {
                Count: > 0,
                Trace.Identity: { Component: SensorComponent.GpuPin or SensorComponent.PsuPin, Metric: SensorMetric.Current, Channel: >= 1 and <= 6 }
            })
            .GroupBy(series => (series.Trace.Identity.PluginId, series.Trace.DeviceId, series.Trace.Identity.ConnectorId))
            .Select(group => new PinConnector(group.First().Trace.Source, group.Key.DeviceId, group.Key.ConnectorId,
                [.. group.OrderBy(series => series.Trace.Identity.Channel)]))
    ];

    public sealed record PinConnector(string Source, string Device, string? Connector, PerformanceSeries[] Pins)
    {
        public string Label => string.IsNullOrWhiteSpace(Connector) ? $"{Source} · {Device}" : $"{Source} · {Device} · Connector {Connector}";
        public bool HasAllPins => Pins.Length == 6 && Pins.Select(pin => pin.Trace.Identity.Channel).Distinct().Count() == 6;
        public override string ToString() => Label;
    }
}
