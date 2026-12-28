using RTXLens.Contracts.Configuration;

namespace RTXLens.Contracts.Fleet;

[Flags]
public enum FleetPermissions
{
    None = 0,
    Monitor = 1,
    History = 2,
    Notifications = 4,
    EditProfiles = 8,
    LimitPower = 16,
    RestorePower = 32,
    ApprovedActions = 64,
    ClearFaults = 128,
    Shutdown = 256,
    ManageMonitoring = 512,
    ManageNotifications = 1024,
    ManageRetention = 2048,
    ConfigurePower = 4096,
    ConfigureShutdown = 8192,
    EnforcePolicies = 16384,
    All = Monitor | History | Notifications | EditProfiles | LimitPower | RestorePower | ApprovedActions | ClearFaults | Shutdown
          | ManageMonitoring | ManageNotifications | ManageRetention | ConfigurePower | ConfigureShutdown | EnforcePolicies
}

public sealed record EnrollmentRequest(string? Host, int Port, string? Invitation)
{
    public string? LanFingerprint { get; init; }
    public Guid PairingWindow { get; init; }
}

public sealed record EnrollmentInvitation(string Code, DateTimeOffset Expires);

public sealed record ManagerAccess(FleetPermissions Permissions, Guid[]? ApprovedBindings = null);

public enum FleetConnection { Pending, Connecting, Connected, Offline, Rejected, Incompatible, Paused }

public sealed record FleetPeer(
    Guid LinkId,
    Guid MachineId,
    string Name,
    string Host,
    int Port,
    string Fingerprint,
    FleetPermissions Permissions,
    FleetConnection Connection)
{
    // ReSharper disable once TypeWithSuspiciousEqualityIsUsedInRecord.Global
    public Guid[] ApprovedBindings { get; init; } = [];
    public string? ComparisonCode { get; init; }
    public DateTimeOffset? ApprovalExpires { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
}

public sealed record FleetEndpoint(string Name, string Host, int Port, string Fingerprint, Guid PairingWindow);

public sealed record FleetStatus(FleetManagementOptions Options, string Name)
{
    public string? Issue { get; init; }
    public AgentPolicyReport? AppliedPolicy { get; init; }
    public ApprovedSafeguard[] Safeguards { get; init; } = [];
    public bool Listening { get; init; }
    public DateTimeOffset? InvitationExpires { get; init; }
    public FleetPeer[] Agents { get; init; } = [];
    public FleetPeer? Manager { get; init; }
    public string? Fingerprint { get; init; }
}