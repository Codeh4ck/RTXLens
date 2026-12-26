namespace RTXLens.Contracts.Fleet;

public sealed record FleetDashboard(string Manager, FleetWorkstation[] Workstations, FleetActivity[] Activity);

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
    FleetIncident[] History);

public sealed record FleetActivity(Guid LinkId, DateTimeOffset Timestamp, string Description);

public sealed record FleetTelemetry(FleetGpu[] Gpus, FleetWarning[] Warnings, FleetMonitor[]? Monitors)
{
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
    double? PowerLimit = null);

public sealed record FleetSource(string PluginId, string DeviceId, string? ConnectorId);

public sealed record FleetMonitor(FleetSource Source, string? GpuId, string Name, double?[] Amps, double? Voltage, double? Limit = null);

public sealed record FleetWarning(
    string EpisodeId,
    FleetSource Source,
    string? GpuId,
    string Title,
    string Detail,
    DateTimeOffset StartedAt,
    bool Notify);

public sealed record FleetIncident(Guid Id, string Title, string Source, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string Status);