namespace RTXLens.Presentation.Performance.Comparison;

public static class FramePacingAnalysis
{
    public const int SlowFrameLimit = 20;
    public sealed record Summary(int Frames, double? Median, double? P99, double? Longest, int SlowCount, PerformanceSample[] Slowest);

    public static Summary Measure(ComparisonSignal? signal, ComparisonInterval range, double budget, CancellationToken token = default)
    {
        if (signal is null || !signal.Trace.IsFrameTime || range.Duration <= 0)
        {
            return new(0, null, null, null, 0, []);
        }

        var durations = new List<double>();
        var slowest = new PriorityQueue<PerformanceSample, (double Duration, double ReverseTime)>();
        var slowCount = 0;

        foreach (var sample in signal.PlotSamples(range))
        {
            token.ThrowIfCancellationRequested();

            if (sample.Seconds < range.Start || sample.Seconds > range.End || sample.Value is not { } ms)
            {
                continue;
            }

            durations.Add(ms);

            if (ms > budget)
            {
                slowCount++;
                slowest.Enqueue(sample, (ms, -sample.Seconds));

                if (slowest.Count > SlowFrameLimit)
                {
                    slowest.Dequeue();
                }
            }
        }

        if (durations.Count == 0)
        {
            return new(0, null, null, null, 0, []);
        }

        durations.Sort();

        token.ThrowIfCancellationRequested();

        var middle = durations.Count / 2;
        var median = durations.Count % 2 == 0 ? (durations[middle - 1] + durations[middle]) / 2 : durations[middle];
        var p99 = durations[(int)Math.Ceiling(durations.Count * 0.99) - 1];

        return new(durations.Count, median, p99, durations[^1], slowCount,
            [.. slowest.UnorderedItems.Select(item => item.Element).OrderByDescending(sample => sample.Value).ThenBy(sample => sample.Seconds)]);
    }
}
