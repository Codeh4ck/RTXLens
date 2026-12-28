using System.Collections.Immutable;
using System.Text.Json.Serialization;
using RTXLens.Contracts.Enums;

namespace RTXLens.Contracts.Fleet;

public sealed record FleetDashboard(string Manager, FleetWorkstation[] Workstations, FleetActivity[] Activity)
{
    public WorkstationDeployment[] Deployments { get; init; } = [];
    public FleetPolicy[] Policies { get; init; } = [];
    public FleetGroup[] Groups { get; init; } = [];
    public int RetentionDays { get; init; } = 30;
    public long ArchiveChanges { get; init; }
}

public sealed record FleetGroup(Guid Id, string Name, ImmutableArray<Guid> Members)
{
    public const int MaxNameLength = 64;

    public bool CanSaveName(IEnumerable<FleetGroup> groups) =>
        !string.IsNullOrWhiteSpace(Name)
        && Name.Length <= MaxNameLength
        && !Name.Any(char.IsControl)
        && !Name.Equals("All workstations", StringComparison.OrdinalIgnoreCase)
        && !Name.Equals("Ungrouped", StringComparison.OrdinalIgnoreCase)
        && !groups.Any(g => g.Id != Id && g.Name.Equals(Name, StringComparison.OrdinalIgnoreCase));
}

public sealed record FleetArchiveCursor(DateTimeOffset Time, string Key);

public sealed record FleetArchiveQuery(bool Activity, ImmutableArray<Guid> Links)
{
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? Until { get; init; }
    public string? Category { get; init; }
    public string? Status { get; init; }
    public int? GpuNumber { get; init; }
    public Guid? CommandId { get; init; }
    public Guid? IncidentId { get; init; }
    public FleetArchiveCursor? Anchor { get; init; }
    public bool Newer { get; init; }
    public const int PageSize = 5;
}

public sealed record FleetArchiveEntry(
    Guid LinkId,
    FleetArchiveCursor Cursor,
    FleetIncident? Incident = null,
    FleetActivity? Activity = null,
    FleetWarning? Warning = null);

public sealed record FleetArchivePage(FleetArchiveEntry[] Items, int Offset, int Total);

public sealed record FleetWorkstation(
    Guid LinkId,
    Guid MachineId,
    string Name,
    string Host,
    FleetConnection Connection,
    FleetPermissions Permissions,
    DateTimeOffset? LastSeen,
    FleetTelemetry? Telemetry,
    double[] PowerTrend,
    FleetIncident[] History)
{
    public string[] MissingDevices { get; init; } = [];
    public string[] AcknowledgedEpisodes { get; init; } = [];
    public FleetActivity? UnconfirmedCommand { get; init; }
    public FleetStationState? State { get; init; }
    public DateTimeOffset? StateReportedAt { get; init; }
    public FleetLastReading? LastReading { get; init; }
}

public sealed record FleetLastReading(DateTimeOffset ObservedAt, FleetGpu[] Gpus);

public sealed record FleetDevice(string Plugin, string Id, string Name, string[] Connectors);

public sealed record FleetPlugin(string Id, bool Enabled, int PollIntervalMs, int StaleAfterMs);

public sealed record FleetProtection(string Profile, bool Enabled, int? ShutdownSeconds, uint? LimitMilliwatts);

public sealed record FleetStationState(
    FleetDevice[] Devices,
    string[] UnavailablePlugins,
    long ConfigurationRevision,
    bool NotificationsEnabled,
    FleetProtection[] Protection,
    Configuration.HeldGpuLimit[] HeldLimits,
    DateTimeOffset? ShutdownAt)
{
    public AgentPolicyReport? AppliedPolicy { get; init; }
    public PolicyTarget[] PolicyTargets { get; init; } = [];
    public bool WarningStateUnavailable { get; init; }
    public FleetPlugin[] Plugins { get; init; } = [];
    public int? StreamIntervalMs { get; init; }
}

public sealed record FleetActivityPage(FleetActivity[] Items, long? Next);

public sealed record FleetHistoryPage(FleetIncident[] Items, long? Next);

public sealed record FleetCommandTrace(Guid Id, WorkstationAction Action, DateTimeOffset RequestedAt)
{
    public string? WarningEpisodeId { get; init; }
    public DateTimeOffset? InterruptedAt { get; init; }
    public CommandOutcome? Outcome { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
}

public sealed record FleetActivity(Guid LinkId, DateTimeOffset Timestamp, string Description)
{
    public FleetCommandTrace? Command { get; init; }
    public string? AcknowledgedEpisode { get; init; }
    public string Category { get; init; } = "Connection";
    public string? GpuId { get; init; }
}

public sealed record FleetTelemetry(FleetGpu[] Gpus, FleetWarning[] Warnings, FleetMonitor[]? Monitors)
{
    public bool HasUnassignedMonitors { get; init; }
    public FleetInspection? Inspection { get; init; }

    public double? BoardPower => Gpus.Length > 0 && Gpus.All(gpu => gpu.Watts.HasValue)
        ? Gpus.Sum(gpu => gpu.Watts)
        : null;
}

public sealed record FleetGpu(
    string Id,
    string Name,
    double? Watts,
    double? CoreCelsius,
    double? Usage = null,
    double? MemoryUsedMb = null,
    double? MemoryTotalMb = null,
    double? PowerLimit = null,
    double? VramCelsius = null)
{
    public string? DeviceId { get; init; }
}

public sealed record FleetSource(string PluginId, string DeviceId, string? ConnectorId);

public sealed record FleetMonitor(FleetSource Source, string? GpuId, string Name, double?[] Amps, double? Voltage, double? Limit = null)
{
    public FleetSensor[] Sensors { get; init; } = [];
}

public sealed record FleetInspection(string? GpuId, FleetSensor[] GpuSensors);

public readonly record struct FleetSensor(SensorComponent Component, SensorMetric Metric, SensorUnit Unit, double Value, int? Channel);

public sealed record FleetWarning(
    string EpisodeId,
    FleetSource Source,
    string? GpuId,
    string Title,
    string Detail,
    DateTimeOffset StartedAt,
    bool Notify)
{
    public FleetEvidence? Evidence { get; init; }
    public DateTimeOffset? LastNotificationAt { get; init; }
}

public sealed record FleetEvidence(
    [property: JsonConverter(typeof(JsonStringEnumConverter<SensorUnit>))]
    SensorUnit Unit,
    double Limit,
    double? Measured,
    bool Minimum,
    int PinMask,
    bool Vram);

public sealed record FleetIncident(Guid Id, string Title, string Source, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string Status)
{
    public FleetEvidence? Evidence { get; init; }
    public string? DeviceId { get; init; }
    public string? GpuDeviceId { get; init; }
    public int? Connector { get; init; }
    public string? Detail { get; init; }
}