using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.WireView.Contracts.Common;

namespace RTXLens.Debugging.Api;

public sealed partial class DebugMonitoringApi
{
    private HardwareAssociations _associations = HardwareAssociations.Empty(Guid.NewGuid());
    private readonly Dictionary<string, (DisplayIdentification Status, DeviceDisplayConfig Original)> _displays = [];

    public Task<AssociationOverview> GetAssociationsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RestoreExpiredDisplays();

        var workstation = session.Workstation;
        var devices = new List<HardwareDevice>();
        var sensors = Current.Snapshot.AllSensors().ToArray();

        if (workstation.Enabled)
        {
            devices.AddRange(
                from gpu in workstation.Devices()
                let id = workstation.Cards.FirstOrDefault(card => card.Device.Id == gpu.Id)?.HardwareId ?? "simulation/" + gpu.Id
                select new HardwareDevice(NvidiaIdentity.Id, gpu.Id, gpu.Name, id, [PluginCapability.Telemetry])
                {
                    AdditionalPlugins = gpu.Astral ? ["asus-astral"] : []
                });
        }
        else
        {
            devices.AddRange(sensors
                .Where(item => item.Identity.PluginId == NvidiaIdentity.Id)
                .Select(item => item.Identity.DeviceId)
                .Distinct()
                .Select(address =>
                    new HardwareDevice(NvidiaIdentity.Id, address, "Simulated GPU", "simulation/" + address, [PluginCapability.Telemetry])));
        }

        foreach (var id in sensors.Select(reading => reading.Identity).DistinctBy(id => (id.PluginId, id.DeviceId)))
        {
            switch (id.PluginId)
            {
                case WireViewIdentity.Id:
                    devices.Add(new(id.PluginId, id.DeviceId, "WireView Pro II", id.DeviceId,
                        session.FindWireView(id.DeviceId) is null ? [] : [PluginCapability.DeviceConfigurationRead]));
                    break;
                case MsiIdentity.Id:
                    devices.Add(new HardwareDevice(id.PluginId, id.DeviceId, "MSI PSU", id.DeviceId, []) { Connectors = ["1", "2"] });
                    break;
            }
        }

        if (workstation is { Enabled: true, IdentificationPsu: true })
        {
            devices.Add(new HardwareDevice(MsiIdentity.Id, "debug-psu", "Virtual MSI PSU", "debug-psu", []) { Connectors = ["1", "2"] });
        }

        var inventory = new HardwareInventory(_associations.MachineId, "Virtual workstation", [.. devices], []);
        return Task.FromResult(new AssociationOverview(inventory, _associations, [.. _displays.Values.Select(item => item.Status)]));
    }

    public SensorSnapshot ProbeSnapshot(HardwareInventory inventory, string address, int second, int level, DateTimeOffset observed)
    {
        var workstation = session.Workstation;
        var readings = new List<SensorReading>();

        foreach (var device in inventory.Devices)
        {
            switch (device.PluginId)
            {
                case NvidiaIdentity.Id:
                    {
                        var load = device.DeviceId == address ? level : 0;

                        readings.Add(new(new(NvidiaIdentity.Id, device.DeviceId, SensorComponent.GpuCore, SensorMetric.Utilization),
                            SensorUnit.Percent, 4 + (load * 25), observed));

                        break;
                    }
                case WireViewIdentity.Id:
                    {
                        var gpu = workstation.FindWireViewGpu(device.DeviceId);
                        AddCurrent(SensorComponent.GpuConnector, null, gpu?.Id);

                        break;
                    }
                default:
                    {
                        if (device is { PluginId: MsiIdentity.Id, DeviceId: "debug-psu" })
                        {
                            for (var index = 0; index < device.Connectors.Length; index++)
                            {
                                var card = workstation.Cards.FirstOrDefault(item => item.Slot == index + 1 && item.Connected);
                                AddCurrent(SensorComponent.PsuConnector, device.Connectors[index], card?.Device.Id);
                            }
                        }

                        break;
                    }
            }

            void AddCurrent(SensorComponent component, string? connector, string? gpuId)
            {
                var load = gpuId == address ? level : 0;
                var amps = gpuId is null ? 0 : 1.8 + (load * (connector is null ? 4.7 : 3.9)) + (Math.Sin(second) * 0.1);

                readings.Add(new(new(device.PluginId, device.DeviceId, component, SensorMetric.Current, ConnectorId: connector),
                    SensorUnit.Amperes, amps, observed));
            }
        }

        return new(1, second, observed, [.. readings], [], []);
    }

    public async Task<AssociationOverview> SaveAssociationsAsync(HardwareAssociations changes, CancellationToken token)
    {
        var overview = await GetAssociationsAsync(token);
        _associations = _associations.ValidateChanges(overview.Inventory, changes, clock.GetUtcNow());

        return overview with { Settings = _associations };
    }

    public Task<DisplayIdentification[]> IdentifyDisplayAsync(DisplayRequest request, bool restore, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RestoreExpiredDisplays();

        var id = request.HardwareId;
        if (restore)
        {
            Restore(id);
        }
        else
        {
            if (_displays.ContainsKey(id) || session.GetSimulatedWireViewConfiguration(id) is not { Display: { } display } config)
            {
                throw new ArgumentException("Select an available simulated WireView.");
            }

            var (temporary, cue) = DisplayCue.Create(display, request);

            session.ApplySimulatedWireViewConfiguration(id, config with { Display = temporary });
            _displays[id] = (new(id, cue, clock.GetUtcNow().AddSeconds(15)), display);
        }

        return Task.FromResult<DisplayIdentification[]>([.. _displays.Values.Select(item => item.Status)]);
    }

    public void RestoreExpiredDisplays(bool all = false)
    {
        foreach (var item in _displays.Values.Where(item => all || item.Status.ExpiresAt <= clock.GetUtcNow()).ToArray())
        {
            Restore(item.Status.HardwareId);
        }
    }

    private void Restore(string id)
    {
        if (_displays.TryGetValue(id, out var saved) && session.GetSimulatedWireViewConfiguration(id) is { } config)
        {
            session.ApplySimulatedWireViewConfiguration(id, config with { Display = saved.Original });
            _displays.Remove(id);
        }
    }
}
