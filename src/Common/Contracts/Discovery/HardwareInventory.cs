// ReSharper disable TypeWithSuspiciousEqualityIsUsedInRecord.Global
namespace RTXLens.Contracts.Discovery;

public sealed record HardwareInventory(Guid MachineId, string MachineName, HardwareDevice[] Devices, string[] UnavailablePlugins);

public sealed record HardwareDevice(string PluginId, string DeviceId, string Name, string? HardwareId, PluginCapability[] Capabilities)
{
    // DeviceId remains the address used by existing settings. HardwareId is absent when identity is uncertain
    public string? PreviousHardwareId { get; init; }
    public string[] AdditionalPlugins { get; init; } = [];
    public string[] Connectors { get; init; } = [];
}