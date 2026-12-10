namespace RTXLens.Presentation.Performance.Comparison;

public static class ComparisonAnalysis
{
    public sealed record PairValues(double? Baseline, double? Comparison, double CoveredSeconds);
    public sealed record Statistics(PairValues Average, PairValues Peak, PairValues Integral);
    public sealed record PinRow(int Pin, Statistics Statistics);
    public sealed record Pins(PinRow[] Rows, PairValues PeakSpread);
    public sealed record Dip(double Time, double Before, double After)
    {
        public double Drop => Before - After;
    }

    public static Statistics Measure(ComparisonSignal baseline, ComparisonSignal comparison, ComparisonInterval range, CancellationToken token = default)
    {
        double seconds = 0, totalA = 0, totalB = 0;

        var peakA = double.NegativeInfinity;
        var peakB = double.NegativeInfinity;

        foreach (var slice in Shared(range, token, baseline, comparison))
        {
            var a = slice.Segments[0];
            var b = slice.Segments[1];
            var startA = a.At(slice.Start);
            var endA = a.At(slice.End);
            var startB = b.At(slice.Start);
            var endB = b.At(slice.End);
            var duration = slice.End - slice.Start;

            totalA += ((startA / 2) + (endA / 2)) * duration;
            totalB += ((startB / 2) + (endB / 2)) * duration;

            peakA = Math.Max(peakA, Math.Max(startA, endA));
            peakB = Math.Max(peakB, Math.Max(startB, endB));

            seconds += duration;
        }

        return new(Results(totalA / seconds, totalB / seconds, seconds), Results(peakA, peakB, seconds),
            Results(totalA, totalB, seconds));
    }

    public static PairValues Efficiency(ComparisonSignal baselineFps, ComparisonSignal comparisonFps,
        ComparisonSignal baselinePower, ComparisonSignal comparisonPower, ComparisonInterval range,
        CancellationToken token = default)
    {
        var totals = new double[4];
        var seconds = 0d;

        foreach (var slice in Shared(range, token, baselineFps, comparisonFps, baselinePower, comparisonPower))
        {
            var duration = slice.End - slice.Start;
            for (var index = 0; index < totals.Length; index++)
            {
                var segment = slice.Segments[index];
                totals[index] += ((segment.At(slice.Start) / 2) + (segment.At(slice.End) / 2)) * duration;
            }

            seconds += duration;
        }

        return Results(totals[2] > 0 ? totals[0] / totals[2] : double.NaN, totals[3] > 0 ? totals[1] / totals[3] : double.NaN, seconds);
    }

    public static PairValues TimeBeyond(ComparisonSignal baseline, ComparisonSignal comparison, ComparisonInterval range, double limit, bool above, CancellationToken token = default)
    {
        double seconds = 0, timeA = 0, timeB = 0;
        foreach (var slice in Shared(range, token, baseline, comparison))
        {
            timeA += DurationBeyond(slice.Segments[0], slice.Start, slice.End, limit, above);
            timeB += DurationBeyond(slice.Segments[1], slice.Start, slice.End, limit, above);
            seconds += slice.End - slice.Start;
        }

        return Results(timeA, timeB, seconds);
    }

    public static Pins MeasurePins(RecordingComparison.PinConnector baseline, double baselineAnchor,
        RecordingComparison.PinConnector comparison, double comparisonAnchor, ComparisonInterval range,
        CancellationToken token = default)
    {
        var rows = new List<PinRow>();

        foreach (var pin in baseline.Pins)
        {
            if (comparison.Pins.FirstOrDefault(candidate => candidate.Trace.Identity.Channel == pin.Trace.Identity.Channel) is { } match)
            {
                rows.Add(new(pin.Trace.Identity.Channel!.Value,
                    Measure(new(pin, baselineAnchor), new(match, comparisonAnchor), range, token)));
            }
        }

        if (!baseline.HasAllPins || !comparison.HasAllPins)
        {
            return new([.. rows], new(null, null, 0));
        }

        var signals = baseline.Pins
            .Select(pin => new ComparisonSignal(pin, baselineAnchor))
            .Concat(comparison.Pins.Select(pin => new ComparisonSignal(pin, comparisonAnchor)))
            .ToArray();

        double maximumA = 0, maximumB = 0, seconds = 0;

        foreach (var slice in Shared(range, token, signals))
        {
            maximumA = Math.Max(maximumA, Math.Max(Spread(slice.Segments.AsSpan(0, 6), slice.Start), Spread(slice.Segments.AsSpan(0, 6), slice.End)));
            maximumB = Math.Max(maximumB, Math.Max(Spread(slice.Segments.AsSpan(6, 6), slice.Start), Spread(slice.Segments.AsSpan(6, 6), slice.End)));
            seconds += slice.End - slice.Start;
        }

        return new([.. rows], Results(maximumA, maximumB, seconds));
    }

    public static IEnumerable<PerformanceSample> Difference(ComparisonSignal baseline, ComparisonSignal comparison, ComparisonInterval range, CancellationToken token = default)
    {
        double? previousEnd = null;

        foreach (var slice in Shared(range, token, baseline, comparison))
        {
            var a = slice.Segments[0];
            var b = slice.Segments[1];

            if (previousEnd is { } end && slice.Start > end)
            {
                yield return new(end, null);
            }

            yield return new(slice.Start, Finite(b.At(slice.Start) - a.At(slice.Start)));
            yield return new(slice.End, Finite(b.At(slice.End) - a.At(slice.End)));

            previousEnd = slice.End;
        }
    }

    public static Dip[] FindDips(ComparisonSignal signal, ComparisonInterval range, CancellationToken token = default)
    {
        var largest = new PriorityQueue<Dip, double>();
        foreach (var segment in signal.Segments(range, token))
        {
            if (segment.Start < range.Start || segment.End > range.End || segment.Last >= segment.First)
            {
                continue;
            }

            var dip = new Dip(segment.End, segment.First, segment.Last);
            largest.Enqueue(dip, dip.Drop);

            if (largest.Count > 5)
            {
                largest.Dequeue();
            }
        }

        return [.. largest.UnorderedItems.Select(item => item.Element).OrderByDescending(dip => dip.Drop).ThenBy(dip => dip.Time)];
    }

    private static double Spread(ReadOnlySpan<ComparisonSignal.Segment> pins, double time)
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;

        foreach (var pin in pins)
        {
            var value = pin.At(time);
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }

        return maximum - minimum;
    }

    private static double DurationBeyond(ComparisonSignal.Segment segment, double start, double end, double limit, bool above)
    {
        var first = segment.At(start);
        var last = segment.At(end);
        var startsBeyond = above ? first > limit : first < limit;
        var endsBeyond = above ? last > limit : last < limit;

        if (startsBeyond == endsBeyond)
        {
            return startsBeyond ? end - start : 0;
        }

        var fraction = (limit - first) / (last - first);

        return (end - start) * (startsBeyond ? fraction : 1 - fraction);
    }

    private static PairValues Results(double baseline, double comparison, double seconds) =>
        seconds > 0 ? new(Finite(baseline), Finite(comparison), seconds) : new(null, null, 0);

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private static IEnumerable<Slice> Shared(ComparisonInterval range, CancellationToken token, params ComparisonSignal[] signals)
    {
        if (range.Duration == 0)
        {
            yield break;
        }

        var readers = signals.Select(signal => signal.Segments(range, token).GetEnumerator()).ToArray();
        var segments = new ComparisonSignal.Segment[readers.Length];

        try
        {
            for (var index = 0; index < readers.Length; index++)
            {
                if (!readers[index].MoveNext())
                {
                    yield break;
                }

                segments[index] = readers[index].Current;
            }

            while (true)
            {
                token.ThrowIfCancellationRequested();

                var start = range.Start;
                var end = range.End;

                foreach (var segment in segments)
                {
                    start = Math.Max(start, segment.Start);
                    end = Math.Min(end, segment.End);
                }

                if (end > start)
                {
                    yield return new(start, end, segments);
                }

                if (end >= range.End)
                {
                    yield break;
                }

                for (var index = 0; index < segments.Length; index++)
                {
                    if (Math.Abs(segments[index].End - end) < 0.001)
                    {
                        if (!readers[index].MoveNext())
                        {
                            yield break;
                        }

                        segments[index] = readers[index].Current;
                    }
                }
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }
        }
    }

    private readonly record struct Slice(double Start, double End, ComparisonSignal.Segment[] Segments);
}
