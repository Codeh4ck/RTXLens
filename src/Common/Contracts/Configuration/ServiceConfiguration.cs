using RTXLens.Contracts.Monitoring;

namespace RTXLens.Contracts.Configuration;

public sealed record ServiceConfiguration
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; }
    public FleetManagementOptions FleetManagement { get; init; } = new();
    public Warnings.WarningOptions Warnings { get; init; } = new();
    public WidgetConfiguration Widget { get; init; } = new();
    public MonitoringOptions Monitoring { get; init; } = new();
    public Dictionary<string, PluginSettings> Plugins { get; init; } = new(StringComparer.Ordinal);
}

public sealed record FleetManagementOptions(bool Enabled = false, bool ManagerEnabled = false, bool AgentEnabled = false, bool DiscoveryEnabled = false);
