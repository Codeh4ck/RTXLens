using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging.Models;
using RTXLens.Debugging.Processing;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.WireView.Contracts;

namespace RTXLens.Debugging.ViewModels;

public sealed class DebugWireView
{
    private readonly DebugGpu? _card;
    public string GpuId { get; }
    public DebugPluginViewModel Editor { get; }

    internal DebugWireView(string gpuId, DebugGpu? card = null)
    {
        GpuId = gpuId;
        _card = card;
        Editor = new DebugPluginViewModel(WireViewIdentity.Id, card?.Name ?? "Installed GPU")
        {
            DeviceId = card is null ? $"debug-wireview-live-{gpuId}" : $"debug-wireview-gpu-{card.Slot}",
            ModeIndex = (int)DebugSourceMode.Simulated,
            Enabled = false
        };
    }

    internal SensorReading[] Read(DateTimeOffset now, SensorSnapshot? live)
    {
        var readings = DebugReadingBuilder.Build(Editor, [], Editor.DeviceId, now, Source);
        foreach (var metric in Editor.Metrics)
        {
            var reading = readings.First(item => metric.Definition.Matches(item.Identity));
            metric.UpdateEffective(reading.Value, reading.Quality.ToString());
        }

        return readings;

        double Source(DebugMetricDefinition definition)
        {
            if (definition is { Component: SensorComponent.GpuPin, Metric: SensorMetric.Current, Channel: { } pin })
            {
                if (_card is not null)
                {
                    return _card.Pins[pin - 1].Amps;
                }

                var current = live?.Sensors.FirstOrDefault(item => item.Identity.PluginId == AsusIdentity.Id
                    && item.Identity.DeviceId == GpuId && definition.Matches(item.Identity) && item.Quality == ReadingQuality.Valid);

                return current?.Value ?? definition.DefaultValue;
            }

            return definition.DefaultValue;
        }
    }
}
