namespace RTXLens.Presentation.Performance.Comparison;

/// <summary>A recorded series on the shared time axis. The anchor is expressed in recording seconds.</summary>
public sealed record ComparisonSignal(PerformanceSeries Series, double Anchor)
{
    public PerformanceTrace Trace => Series.Trace;

    public double? ValueAt(double alignedSeconds)
    {
        var samples = Series.Samples;
        var local = alignedSeconds + Anchor;
        var index = LowerBound(local);

        if (index < samples.Length && Math.Abs(samples[index].Seconds - local) < 0.001)
        {
            for (; index < samples.Length && Math.Abs(samples[index].Seconds - local) < 0.001; index++)
            {
                if (samples[index].Value is { } exact)
                {
                    return exact;
                }
            }

            return null;
        }

        if (index == 0 || index == samples.Length || samples[index - 1].Value is not { } left || samples[index].Value is not { } right)
        {
            return null;
        }

        return Trace.Stepped ? left : Interpolate(left, right, (local - samples[index - 1].Seconds) / (samples[index].Seconds - samples[index - 1].Seconds));
    }

    public PerformanceSample? RecordedFrameAt(double alignedSeconds)
    {
        var local = alignedSeconds + Anchor;
        var samples = Series.Samples;
        var index = LowerBound(local);

        if (index >= samples.Length || samples[index].Value is null)
        {
            return null;
        }

        var next = samples[index];

        if (Math.Abs(next.Seconds - local) > 0.001)
        {
            if (index == 0 || samples[index - 1].Value is null)
            {
                return null;
            }

            var previous = samples[index - 1];
            if (local - previous.Seconds <= next.Seconds - local)
            {
                next = previous;
            }
        }

        return next with { Seconds = next.Seconds - Anchor };
    }

    public IEnumerable<PerformanceSample> PlotSamples(ComparisonInterval range)
    {
        var samples = Series.Samples;
        var start = Math.Max(0, LowerBound(range.Start + Anchor) - 1);

        for (var index = start; index < samples.Length; index++)
        {
            var sample = samples[index];
            var seconds = sample.Seconds - Anchor;

            yield return sample with { Seconds = seconds };

            if (seconds > range.End)
            {
                yield break;
            }
        }
    }

    internal IEnumerable<Segment> Segments(ComparisonInterval range, CancellationToken token)
    {
        var samples = Series.Samples;
        var stepped = Trace.Stepped;

        for (var index = Math.Max(1, LowerBound(range.Start + Anchor)); index < samples.Length; index++)
        {
            token.ThrowIfCancellationRequested();

            var left = samples[index - 1];
            var right = samples[index];
            var start = left.Seconds - Anchor;
            var end = right.Seconds - Anchor;

            if (start >= range.End)
            {
                yield break;
            }

            if (end > range.Start && end > start && left.Value is { } first && right.Value is { } last)
            {
                yield return new(start, end, first, stepped ? first : last);
            }
        }
    }

    private int LowerBound(double seconds)
    {
        var samples = Series.Samples;
        var low = 0;
        var high = samples.Length;

        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (samples[middle].Seconds < seconds)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static double Interpolate(double first, double last, double offset) => (first * (1 - offset)) + (last * offset);

    internal readonly record struct Segment(double Start, double End, double First, double Last)
    {
        public double At(double seconds) => Interpolate(First, Last, (seconds - Start) / (End - Start));
    }
}
