using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;

namespace RTXLens.Hardware.Nvidia;

public sealed record GpuTelemetry(string DeviceId, string Name, string? HardwareId, bool Primary, string? Error,
    SensorReading[] Readings, NvidiaSample? Pins, string? PinError, string GpuTimings, string PinTimings)
{
    public double? ConnectorWatts =>
        Pins?.Sensors.FirstOrDefault(sensor => sensor is { Name: "12VHPWR Connector", Type: SensorType.Power })?.Value ?? Power(SensorComponent.GpuConnector);

    public double? BoardWatts => Power(SensorComponent.GpuBoard);
    public double? DisplayWatts => ConnectorWatts ?? BoardWatts;

    private double? Power(SensorComponent component) => Readings.FirstOrDefault(reading =>
        reading.Quality == ReadingQuality.Valid && reading.Identity.Component == component && reading.Identity.Metric == SensorMetric.Power)?.Value;
}
