using System.Collections.Immutable;
using System.Text.Json.Serialization;
using static RTXLens.Contracts.Fleet.PolicySetting;
using static RTXLens.Contracts.Fleet.FleetPermissions;

namespace RTXLens.Contracts.Fleet;

public enum PolicyMode
{
    MonitorOnly,
    CopyOnce,
    Managed,
    Enforced
}

public enum PolicyHardware
{
    All,
    Astral,
    WireView,
    Msi,
    PerPin
}

public enum PolicyArea
{
    Connector,
    Temperature,
    Notifications,
    Reactions,
    Monitoring,
    Retention
}

public enum PolicySetting
{
    Current,
    CurrentDelay,
    ImbalanceStart,
    Imbalance,
    ImbalanceDelay,
    LowVoltage,
    HighVoltage,
    Core,
    Memory,
    NotificationsEnabled,
    NotifyOnStart,
    Repeat,
    RepeatSeconds,
    ClearSeconds,
    ReducePower,
    PowerWatts,
    AutoRestore,
    ShutdownEnabled,
    ShutdownDelay,
    StreamInterval,
    NvidiaPoll,
    AstralPoll,
    MsiPoll,
    WireViewPoll,
    AllGpus,
    LogDays,
    LogSize,
    Safeguard
}

public sealed record PolicyField(
    PolicySetting Key,
    string Label,
    PolicyArea Area,
    FleetPermissions Permission,
    double Default,
    double Minimum = 0,
    double Maximum = 1,
    string Unit = "",
    double Step = 1)
{
    public bool Toggle => Math.Abs(Maximum - 1) < 0.001;

    public bool Machine => Area is PolicyArea.Monitoring or PolicyArea.Notifications or PolicyArea.Retention;

    public bool Valid(double value) => double.IsFinite(value) && value >= Minimum && value <= Maximum &&
        Math.Abs((value / Step) - Math.Round(value / Step)) < 0.000001;

    public string Format(double value) => Toggle ? Math.Abs(value - 1) < 0.001 ? "On" : "Off" : $"{value:0.###} {Unit}".TrimEnd();

    public static readonly ImmutableArray<PolicyField> Fields =
    [
        new(Current, "Pin overcurrent", PolicyArea.Connector, EditProfiles, 9.2, 6, 10.5, "A", .01),
        new(CurrentDelay, "Overcurrent duration", PolicyArea.Connector, EditProfiles, 3000, 100, 30000, "ms"),
        new(ImbalanceStart, "Imbalance activation", PolicyArea.Connector, EditProfiles, 6, 1, 10, "A"),
        new(Imbalance, "Current imbalance", PolicyArea.Connector, EditProfiles, 30, 10, 50, "%"),
        new(ImbalanceDelay, "Imbalance duration", PolicyArea.Connector, EditProfiles, 3000, 100, 30000, "ms"),
        new(LowVoltage, "Low pin voltage", PolicyArea.Connector, EditProfiles, 11.5, 5, 11.99, "V", .01),
        new(HighVoltage, "High pin voltage", PolicyArea.Connector, EditProfiles, 12.5, 12.01, 20, "V", .01),
        new(Core, "Core warning", PolicyArea.Temperature, EditProfiles, 81, 30, 120, "°C", .1),
        new(Memory, "VRAM warning", PolicyArea.Temperature, EditProfiles, 85, 30, 120, "°C", .1),
        new(NotificationsEnabled, "Enable notifications", PolicyArea.Notifications, ManageNotifications, 1),
        new(NotifyOnStart, "Notify on start", PolicyArea.Notifications, ManageNotifications, 1),
        new(Repeat, "Repeat while active", PolicyArea.Notifications, ManageNotifications, 0),
        new(RepeatSeconds, "Repeat interval", PolicyArea.Notifications, ManageNotifications, 5, 5, 3600, "s"),
        new(ClearSeconds, "Clear after", PolicyArea.Notifications, ManageNotifications, 2, 0, 60, "s"),
        new(ReducePower, "Limit associated GPU", PolicyArea.Reactions, ConfigurePower, 0),
        new(PowerWatts, "Power limit", PolicyArea.Reactions, ConfigurePower, 300, 1, 2000, "W", .001),
        new(AutoRestore, "Restore when cleared", PolicyArea.Reactions, ConfigurePower, 1),
        new(ShutdownEnabled, "Shut down entire PC", PolicyArea.Reactions, ConfigureShutdown, 0),
        new(ShutdownDelay, "Shutdown delay", PolicyArea.Reactions, ConfigureShutdown, 30, 1, 86399, "s"),
        new(StreamInterval, "Stream interval", PolicyArea.Monitoring, ManageMonitoring, 1000, 100, 30000, "ms"),
        new(NvidiaPoll, "NVIDIA polling", PolicyArea.Monitoring, ManageMonitoring, 1000, 100, 30000, "ms"),
        new(AstralPoll, "Astral polling", PolicyArea.Monitoring, ManageMonitoring, 1000, 100, 30000, "ms"),
        new(MsiPoll, "MSI polling", PolicyArea.Monitoring, ManageMonitoring, 1000, 100, 30000, "ms"),
        new(WireViewPoll, "WireView polling", PolicyArea.Monitoring, ManageMonitoring, 1000, 100, 30000, "ms"),
        new(AllGpus, "Poll all GPUs", PolicyArea.Monitoring, ManageMonitoring, 0),
        new(LogDays, "Event log retention", PolicyArea.Retention, ManageRetention, 7, 1, 90, "days"),
        new(LogSize, "Event log storage", PolicyArea.Retention, ManageRetention, 10, 1, 50, "MB"),
        new(Safeguard, "Run approved Safeguard+ action", PolicyArea.Reactions, ApprovedActions, 0)
    ];

    public static PolicyField For(PolicySetting key) => Fields[(int)key];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public readonly record struct PolicyValue(PolicySetting Key, double Value, bool AllowOverride = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FleetPolicy
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public PolicyMode Mode { get; init; }
    public Guid? GroupId { get; init; }
    public Guid? LinkId { get; init; }
    public string? GpuId { get; init; }
    public string? Model { get; init; }
    public PolicyHardware Hardware { get; init; }
    public string? DeviceId { get; init; }
    public string? Connector { get; init; }
    public ImmutableArray<PolicyValue> Settings { get; init; } = [];

    [JsonIgnore]
    public int Priority => GpuId is not null || DeviceId is not null ? 3 : LinkId.HasValue ? 2 : GroupId.HasValue ? 1 : 0;

    public bool Includes(Guid link, FleetGroup[] groups) => LinkId.HasValue ? LinkId == link :
        GroupId is null || groups.Any(g => g.Id == GroupId && g.Members.Contains(link));

    public string Scope(FleetDashboard fleet) => LinkId is { } link
        ? fleet.Workstations.FirstOrDefault(pc => pc.LinkId == link)?.Name ?? "Removed PC"
        : GroupId is { } group ? fleet.Groups.FirstOrDefault(g => g.Id == group)?.Name ?? "Removed group" : "Entire fleet";

    public FleetPolicy AsTemplate() => this with { Id = Guid.Empty, GroupId = null, LinkId = null, DeviceId = null, GpuId = null };

    public void Validate()
    {
        if (!Text(Name, 64) || Description is not { Length: <= 256 } || Description.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a policy name of up to 64 characters and a description of up to 256.");
        }

        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Hardware) || GroupId == Guid.Empty || LinkId == Guid.Empty
            || (GroupId.HasValue && LinkId.HasValue) || (Priority == 3 && !LinkId.HasValue)
            || (Model is not null && !Text(Model, 80)) || (GpuId is not null && !Text(GpuId, 512))
            || (DeviceId is not null && !Text(DeviceId, 512))
            || (Connector is not null && (Hardware != PolicyHardware.Msi || !Text(Connector, 64))))
        {
            throw new ArgumentException("Check the workstation, GPU and connector selection.");
        }

        if (Settings.IsDefaultOrEmpty
            || Settings.Length > PolicyField.Fields.Length
            || Settings.DistinctBy(v => v.Key).Count() != Settings.Length
            || Settings.Any(v => !Enum.IsDefined(v.Key) || !PolicyField.For(v.Key).Valid(v.Value) || (v.AllowOverride && Mode != PolicyMode.Managed)))
        {
            throw new ArgumentException("Select at least one setting and check its range and override permissions.");
        }

        if (Settings.Any(v => PolicyField.For(v.Key).Machine) && (Priority == 3 || Hardware != PolicyHardware.All || Model is not null))
        {
            throw new ArgumentException("Use a separate policy without hardware filters for PC-wide settings.");
        }

        Require(ReducePower, PowerWatts);
        Require(ShutdownEnabled, ShutdownDelay);
        return;

        static bool Text(string? text, int limit) => !string.IsNullOrWhiteSpace(text) && text.Length <= limit && !text.Any(char.IsControl);

        void Require(PolicySetting toggle, PolicySetting setting)
        {
            if (Settings.Any(v => v.Key == toggle && Math.Abs(v.Value - 1) < 0.001) && Settings.All(v => v.Key != setting))
            {
                throw new ArgumentException($"Include {PolicyField.For(setting).Label} when enabling this reaction.");
            }
        }
    }
}

// One row per local control target. A null plugin describes the workstation itself.
public sealed record PolicyTarget(string? Plugin, string? Device, string? Connector, string? GpuId, string Name,
    string? Model, bool Astral, ImmutableArray<PolicyValue> Values)
{
    public string? Owner { get; init; }
    public string? ProfileId { get; init; }
    public Guid? ApprovedBinding { get; init; }
    public string? ApprovedAction { get; init; }
    public bool Ambiguous { get; init; }
    public bool Unavailable { get; init; }
}
