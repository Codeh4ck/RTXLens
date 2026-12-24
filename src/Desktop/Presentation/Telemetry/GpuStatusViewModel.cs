using RTXLens.Plugins.GenericNvidia.Contracts.Warnings;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using System.Globalization;
using System.Text.Json;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Monitoring;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Infrastructure;
using RTXLens.Presentation.Settings;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;

namespace RTXLens.Presentation.Telemetry;

public sealed class GpuStatusViewModel : ObservableObject
{
    public const string PluginId = NvidiaIdentity.Id;

    private DateTimeOffset? _lastObservedAt;
    private int _staleAfterMs = 5000;

    public string GpuUsageText { get; private set => Set(ref field, value); } = "-";
    public string CoreVoltageText { get; private set => Set(ref field, value); } = "-";
    public string PowerText { get; private set => Set(ref field, value); } = "Unavailable";
    public string PowerLabel { get; private set => Set(ref field, value); } = "Connector Power";
    public string CurrentText { get; private set => Set(ref field, value); } = "Unavailable";
    public string VoltageText { get; private set => Set(ref field, value); } = "Unavailable";
    public string BoardPowerText { get; private set; } = "Unavailable";
    public string VramFreeText { get; private set; } = "Unavailable";
    public string DeviceText { get; private set => Set(ref field, value); } = "Selected GeForce RTX GPU";
    public string State { get; private set => Set(ref field, value); } = "Waiting for telemetry";

    public bool IsUnavailable
    {
        get;
        private set => Set(ref field, value);
    } = true;

    public MetricViewModel CoreClock { get; } = new("Core clock", iconName: "vcore");
    public MetricViewModel MemoryClock { get; } = new("Memory clock", iconName: "vram");
    public MetricViewModel CrossbarClock { get; } = new("Crossbar clock", iconName: "vcore");
    public MetricViewModel SystemClock { get; } = new("GPU system clock", iconName: "vcore");
    public bool ShowInternalClocksOnGpuStatusPanels { get; private set => Set(ref field, value); }
    public bool HasCrossbarClock { get; private set => Set(ref field, value); }
    public bool HasSystemClock { get; private set => Set(ref field, value); }
    public MetricViewModel VramUsage { get; } = new("VRAM usage", iconName: "vramusage");
    public MetricViewModel CoreTemperature { get; } = new("Core", iconName: DesktopIcons.Temperature);
    public MetricViewModel MemoryTemperature { get; } = new("VRAM", iconName: DesktopIcons.Temperature);
    public MetricViewModel HotspotTemperature { get; } = new("Hotspot", iconName: DesktopIcons.Temperature);
    public MetricViewModel Fan1 { get; } = new("Fans", iconName: DesktopIcons.Fan);
    public MetricViewModel Fan2 { get; } = new("Fan 2", iconName: DesktopIcons.Fan);

    public double VramUsagePercent { get; private set => Set(ref field, value); }
    public bool HasVramUsage { get; private set => Set(ref field, value); }
    public bool HasHotspotTemperature { get; private set => Set(ref field, value); }
    public bool HasSecondFan { get; private set => Set(ref field, value); }
    public sealed record MemoryChipRow(int Channel, string Value);
    public MemoryChipRow[] MemoryChipTemperatures { get; private set => Set(ref field, value); } = [];
    public bool HasMemoryChipTemperatures { get; private set => Set(ref field, value); }
    public GpuDiagnosticsViewModel Diagnostics { get; } = new();

    private readonly MetricViewModel[] _metrics;

    public GpuStatusViewModel()
    {
        _metrics =
        [
            CoreClock,
            MemoryClock,
            CrossbarClock,
            SystemClock,
            VramUsage,
            CoreTemperature,
            MemoryTemperature,
            HotspotTemperature,
            Fan1,
            Fan2
        ];
    }

    public void Apply(SensorSnapshot snapshot, ConfigurationSnapshot? configuration, AppPreferences preferences, DateTimeOffset now, string? deviceId = null, string? deviceName = null)
    {
        ShowInternalClocksOnGpuStatusPanels = preferences.ShowInternalClocksOnGpuStatusPanels;

        var settings = configuration?.Configuration.Plugins.GetValueOrDefault(PluginId);
        var options = settings?.Options?.Deserialize(ClientJsonContext.Default.GenericNvidiaOptions) ?? new GenericNvidiaOptions();

        _staleAfterMs = settings?.StaleAfterMs ?? 5000;

        var health = snapshot.Plugins.FirstOrDefault(plugin => plugin.PluginId == PluginId);
        var primary = snapshot.Sensors.FirstOrDefault(reading => reading.Identity.PluginId == PluginId)?.Identity.DeviceId;
        var secondary = deviceId is not null && deviceId != primary;

        var readings = snapshot.AllSensors()
            .Where(reading => reading.Identity.PluginId == PluginId && reading.Identity.DeviceId == (deviceId ?? primary))
            .ToArray();

        var devices = readings.Select(reading => reading.Identity.DeviceId).Distinct(StringComparer.Ordinal).ToArray();

        if (settings?.Enabled == false || health?.State != PluginState.Ready || devices.Length != 1 || !readings.Any(Valid))
        {
            Clear(health is null ? "GenericNvidia is unavailable. Update or configure the backend service."
                : health.State == PluginState.Ready ? "GPU readings have expired" : health.Message ?? health.State.ToString());

            return;
        }

        IsUnavailable = false;
        State = "Receiving GPU telemetry";
        DeviceText = deviceName ?? (secondary ? devices[0] : health.Message ?? devices[0]);

        _lastObservedAt = readings.Where(Valid).Max(reading => reading.ObservedAt);

        var electrical = options.ElectricalSource switch
        {
            "None" => [],
            "WireView" when snapshot.Plugins.Any(plugin => plugin is { PluginId: WireViewIdentity.Id, State: PluginState.Ready }) =>
                [.. snapshot.Sensors.Where(reading => reading.Identity.PluginId == WireViewIdentity.Id)],
            "WireView" => [],
            _ => readings
        };

        var electricalAge = options.ElectricalSource == "WireView" ? configuration?.Configuration.Plugins.GetValueOrDefault(WireViewIdentity.Id)?.StaleAfterMs ?? 5000 : _staleAfterMs;

        var connectorPower = Input(SensorMetric.Power);
        var boardPower = readings.FirstOrDefault(reading => reading.Identity is { Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power } && Valid(reading))?.Value;

        PowerLabel = connectorPower is null && boardPower is not null ? "Board Power" : "Connector Power";
        PowerText = Format(connectorPower ?? boardPower, "W", 1);

        CurrentText = Format(Input(SensorMetric.Current), "A", 2);
        VoltageText = Format(Input(SensorMetric.Voltage), "V", 2);

        ApplyGpuReadings(readings, Valid, preferences.Fahrenheit);

        CoreTemperature.IsWarning = snapshot.Warnings?.States.Any(warning => warning.PluginId == PluginId
            && warning.DeviceId == devices[0] && warning is { Phase: Contracts.Warnings.WarningPhase.Active, TypeId: GenericNvidiaWarningIds.CoreTemperature }) == true;

        MemoryTemperature.IsWarning = snapshot.Warnings?.States.Any(warning => warning.PluginId == PluginId
            && warning.DeviceId == devices[0] && warning is { Phase: Contracts.Warnings.WarningPhase.Active, TypeId: GenericNvidiaWarningIds.MemoryTemperature }) == true;

        return;

        double? Input(SensorMetric metric)
        {
            if (secondary)
            {
                return snapshot.AllSensors().FirstOrDefault(reading => reading.Identity.DeviceId == deviceId
                    && reading.Identity.PluginId is Plugins.Asus.Contracts.AsusIdentity.Id or PluginId
                    && reading.Identity.Component == SensorComponent.GpuConnector && reading.Identity.Metric == metric && Valid(reading))?.Value;
            }

            var selection = snapshot.Selections.FirstOrDefault(item => item.Name == ConnectorProfiles.SelectionName(metric));
            if (configuration?.Configuration.Monitoring.ConnectorProfiles.Version == 1 || selection is not null)
            {
                var selected = snapshot.Sensors.FirstOrDefault(reading => reading.Identity.Key == selection?.SensorKey);
                var age = configuration?.Configuration.Plugins.GetValueOrDefault(selected?.Identity.PluginId ?? "")?.StaleAfterMs ?? 5000;

                return selected is { Quality: ReadingQuality.Valid, Value: { } number } && double.IsFinite(number)
                                                                                        && snapshot.Plugins.Any(plugin => plugin.PluginId == selected.Identity.PluginId && plugin.State == PluginState.Ready)
                                                                                        && now - selected.ObservedAt <= TimeSpan.FromMilliseconds(age) ? number : null;
            }

            if (electrical.Select(reading => reading.Identity.DeviceId).Distinct().Take(2).Count() != 1)
            {
                return null;
            }

            var reading = electrical.FirstOrDefault(reading => reading.Identity is { Component: SensorComponent.GpuConnector, Channel: 1 }
                                                               && reading.Identity.Metric == metric);

            return reading is { Quality: ReadingQuality.Valid, Value: { } value } && double.IsFinite(value)
                                                                                  && now - reading.ObservedAt <= TimeSpan.FromMilliseconds(electricalAge) ? value : null;
        }

        bool Valid(SensorReading reading) => reading is { Quality: ReadingQuality.Valid, Value: { } value } && double.IsFinite(value)
            && now - reading.ObservedAt <= TimeSpan.FromMilliseconds(_staleAfterMs);
    }

    public void ApplyCapturedReadings(SensorReading[] readings, bool fahrenheit)
    {
        IsUnavailable = false;
        ApplyGpuReadings(readings, reading => reading is { Quality: ReadingQuality.Valid, Value: { } value } && double.IsFinite(value), fahrenheit);
    }

    private void ApplyGpuReadings(SensorReading[] readings, Func<SensorReading, bool> isValid, bool fahrenheit)
    {
        GpuUsageText = Format(Value(SensorComponent.GpuCore, SensorMetric.Utilization), "%", 0);
        CoreVoltageText = Format(Value(SensorComponent.GpuCore, SensorMetric.Voltage) * 1000, "mV", 1);
        BoardPowerText = Format(Value(SensorComponent.GpuBoard, SensorMetric.Power), "W", 1);
        VramFreeText = Format(Value(SensorComponent.GpuMemory, SensorMetric.MemoryFree) / 1024, "GB", 2);

        Diagnostics.Apply(Value);

        CoreClock.Value = Format(Value(SensorComponent.GpuCore, SensorMetric.Clock), "MHz", 0);
        MemoryClock.Value = Format(Value(SensorComponent.GpuMemory, SensorMetric.Clock), "MHz", 0);
        HasCrossbarClock = ApplyDomainClock(SensorComponent.GpuCrossbar, CrossbarClock);
        HasSystemClock = ApplyDomainClock(SensorComponent.GpuSystem, SystemClock);

        var used = Value(SensorComponent.GpuMemory, SensorMetric.MemoryUsed);
        var total = Value(SensorComponent.GpuMemory, SensorMetric.MemoryTotal);
        var reportedVramPercent = Value(SensorComponent.GpuMemory, SensorMetric.Utilization);
        var vramPercent = reportedVramPercent ?? (total is > 0 ? used / total * 100 : null);

        if (used is { } usedMb && total is > 0 and var totalMb)
        {
            HasVramUsage = vramPercent is { } percent && double.IsFinite(percent);
            VramUsagePercent = vramPercent is { } value && HasVramUsage ? Math.Clamp(value, 0, 100) : 0;
            VramUsage.Value = $"{Format(usedMb / 1024, "GB", 2)} / {Format(totalMb / 1024, "GB", 2)} ({Format(vramPercent, "%", 0)})";
        }
        else
        {
            HasVramUsage = false;
            VramUsagePercent = 0;
            VramUsage.Value = "Unavailable";
        }

        var chips = readings
            .Where(reading => reading.Identity is { Component: SensorComponent.GpuMemoryChip, Metric: SensorMetric.Temperature, Channel: > 0 } && isValid(reading))
            .OrderBy(reading => reading.Identity.Channel)
            .Select(reading => new MemoryChipRow(reading.Identity.Channel!.Value, Temperature(reading.Value))).ToArray();

        if (!MemoryChipTemperatures.SequenceEqual(chips))
        {
            MemoryChipTemperatures = chips;
        }

        HasMemoryChipTemperatures = chips.Length > 0;

        var hotspot = Value(SensorComponent.GpuHotspot, SensorMetric.Temperature);

        CoreTemperature.Value = Temperature(Value(SensorComponent.GpuCore, SensorMetric.Temperature));
        MemoryTemperature.Value = Temperature(Value(SensorComponent.GpuMemory, SensorMetric.Temperature));
        HotspotTemperature.Value = Temperature(hotspot);
        HasHotspotTemperature = hotspot.HasValue;

        var fans = readings
            .Where(reading => reading.Identity is { Component: SensorComponent.GpuFan, Metric: SensorMetric.FanSpeed, Channel: > 0 })
            .OrderBy(reading => reading.Identity.Channel).Take(2).ToArray();

        Fan1.Label = fans.Length == 0 ? "Fans" : "Fan 1";
        Fan1.Value = Fan(fans.ElementAtOrDefault(0));
        Fan2.Value = Fan(fans.ElementAtOrDefault(1));
        HasSecondFan = fans.Length > 1;

        return;

        string Fan(SensorReading? fan)
        {
            if (fan is null)
            {
                return "Unavailable";
            }

            var rpm = Format(Value(SensorComponent.GpuFan, SensorMetric.FanSpeed, fan.Identity.Channel), "RPM", 0);
            var duty = Value(SensorComponent.GpuFan, SensorMetric.FanDuty, fan.Identity.Channel);

            return duty is null ? rpm : $"{rpm} ({Format(duty, "%", 0)})";
        }

        double? Value(SensorComponent component, SensorMetric metric, int? channel = null)
        {
            var reading = readings.FirstOrDefault(reading => reading.Identity.Component == component && reading.Identity.Metric == metric
                && reading.Identity.Channel == channel);

            return reading is not null && isValid(reading) ? reading.Value : null;
        }

        bool ApplyDomainClock(SensorComponent component, MetricViewModel metric)
        {
            var reading = readings.FirstOrDefault(item => item.Identity.Component == component && item.Identity.Metric == SensorMetric.Clock);
            metric.Value = reading is not null && isValid(reading) ? Format(reading.Value, "MHz", 0) : "—";

            return reading is not null;
        }

        string Temperature(double? value) => FormatTemperature(value, fahrenheit);
    }

    public void MarkExpired(DateTimeOffset now)
    {
        if (_lastObservedAt is { } observed && now - observed > TimeSpan.FromMilliseconds(_staleAfterMs))
        {
            Clear("GPU readings have expired");
        }
    }

    public void Clear(string message = "Waiting for service connection")
    {
        IsUnavailable = true;
        State = message;
        _lastObservedAt = null;
        PowerText = CurrentText = VoltageText = "Unavailable";
        GpuUsageText = CoreVoltageText = "-";
        PowerLabel = "Connector Power";
        BoardPowerText = VramFreeText = "Unavailable";
        HasCrossbarClock = HasSystemClock = false;
        MemoryChipTemperatures = [];
        HasMemoryChipTemperatures = false;
        HasVramUsage = HasHotspotTemperature = HasSecondFan = false;
        VramUsagePercent = 0;
        Fan1.Label = "Fans";

        Diagnostics.Clear();

        foreach (var metric in _metrics)
        {
            metric.Value = "Unavailable";
            metric.IsWarning = false;
        }
    }

    public static string FormatTemperature(double? value, bool fahrenheit) => Format(fahrenheit ? (value * 9 / 5) + 32 : value, fahrenheit ? "°F" : "°C", 1);

    public static string Format(double? value, string unit, int decimals) => value is { } number && double.IsFinite(number)
        ? number.ToString("F" + decimals, CultureInfo.CurrentCulture) + (unit == "%" ? "" : " ") + unit : "Unavailable";
}
