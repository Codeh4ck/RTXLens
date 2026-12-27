using System.Text.Json.Serialization;
using RTXLens.Contracts.Configuration;
// ReSharper disable TypeWithSuspiciousEqualityIsUsedInRecord.Global

namespace RTXLens.Contracts.Fleet;

public enum WorkstationAction
{
    Unknown,
    ReadOptions,
    SaveProfile,
    LimitPower,
    RestorePower,
    ClearFaults,
    RunSafeguard,
    Shutdown,
    SendTest
}

public sealed record WorkstationCommand(Guid Id, WorkstationAction Action)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WarningEpisodeId { get; init; }
    public string? Target { get; init; }
    public uint? Milliwatts { get; init; }
    public uint? ExpectedLimit { get; init; }
    public RemoteWarningProfile? Profile { get; init; }
    public RemoteWarningProfile? Original { get; init; }

    public static FleetPermissions Required(WorkstationAction action) => action switch
    {
        WorkstationAction.SaveProfile => FleetPermissions.EditProfiles,
        WorkstationAction.LimitPower => FleetPermissions.LimitPower,
        WorkstationAction.RestorePower => FleetPermissions.RestorePower,
        WorkstationAction.ClearFaults => FleetPermissions.ClearFaults,
        WorkstationAction.RunSafeguard => FleetPermissions.ApprovedActions,
        WorkstationAction.SendTest => FleetPermissions.Notifications,
        WorkstationAction.Shutdown => FleetPermissions.Shutdown,
        _ => FleetPermissions.None
    };

    public bool Allowed(FleetPermissions permissions) =>
        Id != Guid.Empty
        && (Action == WorkstationAction.ReadOptions || (Required(Action) is not FleetPermissions.None && permissions.HasFlag(Required(Action))));
}

public sealed record RemoteWarningProfile(
    string Id,
    string Name,
    string PluginId,
    string? DeviceId,
    string? ConnectorId,
    bool Enabled,
    ConnectorWarningLimits? Limits,
    bool LocalOnly = false);

public sealed record RemoteGpuLimit(string HardwareId, string DeviceId, string Name, uint Minimum, uint Current, uint? Original);

public sealed record ApprovedSafeguard(Guid Id, string Name, int Connector, int DelayMs, bool Simulation);

public sealed record RemoteWireView(string HardwareId, string DeviceId);

public sealed record WorkstationOptions
{
    public RemoteGpuLimit[] Gpus { get; init; } = [];
    public RemoteWireView[] WireViews { get; init; } = [];
    public RemoteWarningProfile[] Profiles { get; init; } = [];
    public WarningProfileTarget[] Sources { get; init; } = [];
    public ConnectorWarningLimits? Defaults { get; init; }
    public ApprovedSafeguard[] Actions { get; init; } = [];
}

public enum CommandOutcome { Unconfirmed, Rejected, Completed, Requested }

public sealed record WorkstationResult(Guid Id, CommandOutcome Outcome, string Message, WorkstationOptions? Options = null);