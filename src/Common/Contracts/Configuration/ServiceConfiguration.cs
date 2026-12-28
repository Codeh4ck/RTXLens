using System.Text.Json.Serialization;
using RTXLens.Contracts.Monitoring;

namespace RTXLens.Contracts.Configuration;

public sealed record ServiceConfiguration
{
    public const int CurrentSchemaVersion = 1;

    [JsonIgnore]
    public Fleet.AgentPolicy? InstalledPolicy { get; init; }
    public int SchemaVersion { get; init; }
    public FleetManagementOptions FleetManagement { get; init; } = new();
    public Warnings.WarningOptions Warnings { get; init; } = new();
    public WidgetConfiguration Widget { get; init; } = new();
    public MonitoringOptions Monitoring { get; init; } = new();
    public Dictionary<string, PluginSettings> Plugins { get; init; } = new(StringComparer.Ordinal);
}

public sealed record FleetManagementOptions(bool Enabled = false, bool ManagerEnabled = false, bool AgentEnabled = false, bool DiscoveryEnabled = false, int Port = 59277)
{
    public int RetentionDays { get; init; } = 30;
    public ManagerAddressMode AddressMode { get; init; }
    public string? AdvertisedHost { get; init; }
    public int? ExternalPort { get; init; }

    public string InvitationHost(string localName) => AddressMode == ManagerAddressMode.Lan ? localName : AdvertisedHost?.Trim() ?? "";
    public int InvitationPort() => AddressMode == ManagerAddressMode.Custom ? ExternalPort ?? Port : Port;

    public void ValidateNetwork()
    {
        if (RetentionDays is < 1 or > 365)
        {
            throw new ArgumentException("Choose a fleet retention period from 1 to 365 days.");
        }

        if (Port is < 1 or > 65535 || ExternalPort is < 1 or > 65535 || !Enum.IsDefined(AddressMode))
        {
            throw new ArgumentException("Choose a connection mode and TCP ports between 1 and 65535.");
        }

        if (AddressMode != ManagerAddressMode.Lan && !Fleet.PairingInvitation.IsHost(AdvertisedHost?.Trim()))
        {
            throw new ArgumentException("Enter a hostname or IP address without a URL, path or port.");
        }
    }
}

public enum ManagerAddressMode { Lan, Vpn, Custom }
