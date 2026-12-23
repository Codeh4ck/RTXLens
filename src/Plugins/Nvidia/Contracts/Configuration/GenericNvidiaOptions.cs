using System.Text.Json.Serialization;
using RTXLens.Contracts.Warnings;

namespace RTXLens.Plugins.GenericNvidia.Contracts.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<GpuPollingMode>))]
public enum GpuPollingMode
{
    Selected,
    Multiple,
    All
}

public sealed record GpuTemperatureProfile(double? CoreC, double? MemoryC, WarningPolicy? Notifications = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
[method: JsonConstructor]
public sealed record GenericNvidiaOptions(
    string? DeviceId = null,
    double? CoreTemperatureWarningC = 81,
    double? MemoryTemperatureWarningC = 85,
    string ElectricalSource = "Automatic")
{
    public GenericNvidiaOptions() : this(DeviceId: null) { }

    public GpuPollingMode PollingMode { get; init; }
    public string[] AdditionalDeviceIds { get; init => field = value ?? []; } = [];

    public Dictionary<string, GpuTemperatureProfile> TemperatureOverrides { get; init => field = value ?? []; } = [];

    public void Validate()
    {
        if (DeviceId is not null && string.IsNullOrWhiteSpace(DeviceId))
        {
            throw new ArgumentException("GPU selection must be null or a nonempty device identifier.");
        }

        if (!Enum.IsDefined(PollingMode) || AdditionalDeviceIds.Any(string.IsNullOrWhiteSpace)
                                         || AdditionalDeviceIds.Distinct(StringComparer.Ordinal).Count() != AdditionalDeviceIds.Length)
        {
            throw new ArgumentException("Select a valid GPU polling mode and unique device identifiers.");
        }

        if (TemperatureOverrides.Count > 128 || TemperatureOverrides.Any(pair =>
                string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 128 || pair.Value is null || pair.Value.Notifications?.IsValid() == false))
        {
            throw new ArgumentException("Check the GPU temperature profiles and notification settings.");
        }

        foreach (var threshold in TemperatureOverrides.Values.SelectMany(profile => new[] { profile.CoreC, profile.MemoryC })
                     .Append(CoreTemperatureWarningC).Append(MemoryTemperatureWarningC))
        {
            if (threshold is { } value && (!double.IsFinite(value) || value is < 30 or > 120))
            {
                throw new ArgumentException("GPU temperature warning thresholds must be between 30 and 120 °C.");
            }
        }

        if (ElectricalSource is not ("Automatic" or "WireView" or "None"))
        {
            throw new ArgumentException("GPU electrical source must be Automatic, WireView or None.");
        }
    }
}
