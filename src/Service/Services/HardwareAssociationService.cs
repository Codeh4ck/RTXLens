using System.Text.Json;
using RTXLens.Contracts.Discovery;
using RTXLens.Core.Configuration;
using RTXLens.Service.Configuration;

namespace RTXLens.Service.Services;

internal interface IWarningHardware
{
    AssociationOverview? Latest { get; }
    AssociationOverview Read(CancellationToken token);
}

internal sealed class HardwareAssociationService(RuntimeConfigurationFile file, HardwareInventoryService inventory, TimeProvider clock) : IWarningHardware
{
    public volatile WidgetDevices? WidgetSelection;
    private volatile AssociationOverview? _latest;

    public AssociationOverview? Latest => _latest;

    private readonly string _path = Path.Combine(Path.GetDirectoryName(file.Path)!, "hardware-associations.json");
    private readonly Lock _associationsLock = new();

    public AssociationOverview Read(CancellationToken token) => Read(token, null);

    public AssociationOverview Read(CancellationToken token, HardwareAssociations? changes)
    {
        using (_associationsLock.EnterScope())
        {
            var devices = inventory.Discover(token);
            var json = AppJsonContext.Default.HardwareAssociations;

            var settings = File.Exists(_path)
                ? JsonSerializer.Deserialize(File.ReadAllText(_path), json) ?? throw new InvalidDataException("Invalid association file.")
                : HardwareAssociations.Empty(devices.MachineId);

            if (settings.MachineId != devices.MachineId || settings.Links is null || settings.Names is null)
            {
                throw new InvalidDataException("The saved hardware associations do not belong to this machine.");
            }

            if (changes is not null)
            {
                if (changes.Revision != settings.Revision || changes.MachineId != devices.MachineId)
                {
                    throw new ConfigurationConflictException();
                }

                settings = settings.ValidateChanges(devices, changes, clock.GetUtcNow());
                SettingsProfileStore.WriteAtomically(_path, JsonSerializer.Serialize(settings, json));
            }

            return _latest = new(devices, settings, []);
        }
    }
}
