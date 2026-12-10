using RTXLens.Contracts.Enums;

namespace RTXLens.Presentation.Performance.Comparison;

public sealed record ComparisonMetric(SensorComponent Component, SensorMetric Metric, int? Channel, string Unit)
{
    public static ComparisonMetric From(PerformanceTrace trace) =>
        new(trace.Identity.Component, trace.Identity.Metric, trace.Identity.Channel, trace.Unit);

    public bool CanSubtract => Metric is not (SensorMetric.PerformanceState or SensorMetric.ActiveClockReasons
        or SensorMetric.LinkGeneration or SensorMetric.FrameTime);

    public static string Name(PerformanceTrace trace)
    {
        var component = trace.Identity.Component;
        if (component is SensorComponent.GpuPin or SensorComponent.PsuPin)
        {
            return $"Pin {trace.Identity.Channel} current";
        }

        if (trace.Group == "GPU temperatures")
        {
            return component switch
            {
                SensorComponent.GpuCore => "Core temperature",
                SensorComponent.GpuMemory => "VRAM temperature",
                _ => "Hotspot temperature"
            };
        }

        if (trace.Label.StartsWith(trace.Source, StringComparison.Ordinal))
        {
            var separator = trace.Label.LastIndexOf(" · ", StringComparison.Ordinal);
            if (separator >= trace.Source.Length)
            {
                return trace.Label[(separator + 3)..];
            }
        }

        return trace.Label;
    }
}
