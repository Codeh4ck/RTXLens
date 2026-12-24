using System.Text.Json.Serialization;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Alerts;

namespace RTXLens.Contracts.Sensors;

public sealed record SensorSnapshot(
    int SchemaVersion,
    long Sequence,
    DateTimeOffset Timestamp,
    SensorReading[] Sensors,
    PluginHealth[] Plugins,
    ResolvedSelection[] Selections,
    long ConfigurationRevision = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Discovery.WidgetDevices? WidgetDevices { get; init; }

    public SensorReading[] AdditionalSensors { get; init; } = [];

    public IEnumerable<SensorReading> AllSensors() => AdditionalSensors.Length == 0 ? Sensors : Sensors.Concat(AdditionalSensors);

    public Configuration.ActiveSettingsProfile? SettingsProfile { get; init; }
    public Warnings.PinWarningLimit[]? PinWarningLimits { get; init; }
    public Warnings.WarningSnapshot? Warnings { get; init; }
    public SensorAlert[] Alerts { get; init; } = [];
    public SafeguardExecutionNotice[]? SafeguardExecutions { get; init; }
}