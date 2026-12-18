namespace RTXLens.Presentation.Performance;

public sealed record PerformanceSeries(PerformanceTrace Trace, bool Selected, bool Available, int Offset, int Count, PerformanceSample[] Samples)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public PerformanceTrace? SelectorTrace { get; init; } = Trace;
}
