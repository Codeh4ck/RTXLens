using System.Text.Json;
using RTXLens.Contracts.Discovery;
using RTXLens.Core.Plugins;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Service.Configuration;

namespace RTXLens.Service.Services;

internal sealed record MachineIdentity(Guid MachineId, Dictionary<string, string> HardwareIds);

internal sealed class HardwareInventoryService(ILogger<HardwareInventoryService> logger, RuntimeConfigurationFile file, IEnumerable<ISensorPluginFactory> factories)
{
    private readonly string _path = Path.Combine(Path.GetDirectoryName(file.Path)!, "machine-identity.json");
    private readonly Lock _machineIdentityLock = new();

    public Guid MachineId
    {
        get
        {
            using (_machineIdentityLock.EnterScope())
            {
                return Identify([], []).MachineId;
            }
        }
    }

    public HardwareInventory Discover(CancellationToken token)
    {
        var unavailable = new List<string>();

        using (_machineIdentityLock.EnterScope())
        {
            token.ThrowIfCancellationRequested();

            var devices = new List<HardwareDevice>();
            foreach (var factory in factories)
            {
                token.ThrowIfCancellationRequested();

                try
                {
                    devices.AddRange(factory.DiscoverHardware(token));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "Inventory unavailable for {Plugin}", factory.Id);
                    unavailable.Add(factory.Id);
                }
            }

            return Identify(devices, [.. unavailable]);
        }
    }

    private HardwareInventory Identify(List<HardwareDevice> devices, string[] unavailable)
    {
        var json = AppJsonContext.Default.MachineIdentity;
        var existing = File.Exists(_path);
        var machine = existing ? JsonSerializer.Deserialize(File.ReadAllText(_path), json) : new MachineIdentity(Guid.NewGuid(), []);

        if (machine is null || machine.MachineId == Guid.Empty || machine.HardwareIds is null)
        {
            throw new InvalidDataException("Invalid RTX Lens machine identity.");
        }

        var duplicates = devices
            .Where(device => device.HardwareId is not null)
            .GroupBy(device => device.HardwareId)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();

        var changed = !existing;
        for (var index = 0; index < devices.Count; index++)
        {
            var device = devices[index];
            if (device.HardwareId is not { } id || duplicates.Contains(id))
            {
                devices[index] = device with { HardwareId = null };
                continue;
            }

            // PCI device and subsystem IDs can change when a different board occupies the same slot
            var location = NvidiaPciIdentity.TryParse(device.DeviceId, out var pci)
                ? $"{device.PluginId}/{pci.Bus:x2}/{pci.Slot:x2}"
                : $"{device.PluginId}/{device.DeviceId}";

            var previous = machine.HardwareIds.GetValueOrDefault(location);

            if (previous != id)
            {
                devices[index] = device with { PreviousHardwareId = previous };
                machine.HardwareIds[location] = id;

                changed = true;
            }
        }

        if (changed)
        {
            SettingsProfileStore.WriteAtomically(_path, JsonSerializer.Serialize(machine, json));
        }

        return new HardwareInventory(machine.MachineId, Environment.MachineName, [.. devices], unavailable);
    }
}