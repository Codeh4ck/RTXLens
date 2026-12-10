// ReSharper disable AccessToDisposedClosure
namespace RTXLens.Presentation.Performance.Comparison;

public static class ComparisonPlotSamples
{
    // Keep originals for small views and preserve extrema and discontinuities when sampling by pixel.
    public static PerformanceSample[] Reduce(IEnumerable<PerformanceSample> source, ComparisonInterval range, int width, CancellationToken token)
    {
        width = Math.Clamp(width, 200, 2400);

        var limit = width * 4;
        using var enumerator = source.GetEnumerator();

        var buffered = new List<PerformanceSample>(limit);

        while (buffered.Count < limit && enumerator.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            buffered.Add(enumerator.Current);
        }

        if (buffered.Count < limit || !enumerator.MoveNext())
        {
            return [.. buffered];
        }

        var reduced = new List<PerformanceSample>();
        var column = -1;
        var gap = false;
        var first = default((int Index, PerformanceSample Sample));
        var last = first;
        var low = first;
        var high = first;
        var cursor = 0;

        foreach (var sample in AllSamples())
        {
            token.ThrowIfCancellationRequested();

            var pixel = Math.Clamp((int)((sample.Seconds - range.Start) / range.Duration * width), 0, width - 1);
            var point = (++cursor, sample);

            if (pixel != column)
            {
                Flush();

                column = pixel;
                first = low = high = point;
                gap = false;
            }

            last = point;
            if (sample.Value is not { } value)
            {
                gap = true;
                continue;
            }

            if (low.Sample.Value is not { } minimum || value < minimum)
            {
                low = point;
            }

            if (high.Sample.Value is not { } maximum || value > maximum)
            {
                high = point;
            }
        }

        Flush();
        return [.. reduced];

        void Flush()
        {
            if (column < 0)
            {
                return;
            }

            if (gap)
            {
                reduced.Add(new(first.Sample.Seconds, null));
            }

            foreach (var point in new[] { first, low, high, last }.DistinctBy(point => point.Index).OrderBy(point => point.Index))
            {
                if (point.Sample.Value is not null)
                {
                    reduced.Add(point.Sample);
                    if (gap)
                    {
                        reduced.Add(new(point.Sample.Seconds, null));
                    }
                }
            }
        }

        IEnumerable<PerformanceSample> AllSamples()
        {
            foreach (var sample in buffered)
            {
                yield return sample;
            }

            do
            {
                yield return enumerator.Current;
            }
            while (enumerator.MoveNext());
        }
    }
}
