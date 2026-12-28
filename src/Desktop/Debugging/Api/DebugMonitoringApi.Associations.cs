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

    private readonly Dictionary<MonitorSource, string> _liveConnections = [];
    private readonly Dictionary<(string Plugin, string Address), string> _liveNames = [];

    public DebugMonitoringApi(DebugSession session, TimeProvider clock, AssociationOverview? live, SensorSnapshot? snapshot) : this(session, clock)
    {
        if (live is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var devices = live.Inventory.Devices;
        var gpus = devices.Where(item => item.PluginId == NvidiaIdentity.Id).ToArray();

        var links = new List<HardwareLink>();
        var names = new List<GpuAlias>();

        foreach (var device in devices)
        {
            _liveNames[(device.PluginId, device.DeviceId)] = $"Live · {device.Name}";
        }

        foreach (var alias in live.Settings.Names)
        {
            if (gpus.FirstOrDefault(device => device.HardwareId == alias.HardwareId) is { } gpu)
            {
                names.Add(new("simulation/" + gpu.DeviceId, alias.Name));
            }
        }

        var automatic = live.AutomaticSources(snapshot, now);
        var inferred = automatic.Select(source => new HardwareLink(source, gpus[0].HardwareId, "Automatic", now));

        foreach (var link in live.Settings.Links.Concat(inferred))
        {
            var monitor = devices.FirstOrDefault(item => item.PluginId == link.Source.PluginId && item.HardwareId == link.Source.HardwareId);

            if (monitor is null)
            {
                continue;
            }

            var source = link.Source with { HardwareId = monitor.DeviceId };

            if (link.GpuId is null)
            {
                links.Add(link with { Source = source });
            }
            else if (gpus.FirstOrDefault(item => item.HardwareId == link.GpuId) is { } gpu)
            {
                _liveConnections[source] = gpu.DeviceId;
                links.Add(link with { Source = source, GpuId = "simulation/" + gpu.DeviceId });
            }
        }

        _associations = _associations with { Links = [.. links], Names = [.. names] };
    }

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
                    new HardwareDevice(NvidiaIdentity.Id, address, _liveNames.GetValueOrDefault((NvidiaIdentity.Id, address), "Simulated GPU"), "simulation/" + address, [PluginCapability.Telemetry])));
        }

        foreach (var id in sensors.Select(reading => reading.Identity).DistinctBy(id => (id.PluginId, id.DeviceId)))
        {
            switch (id.PluginId)
            {
                case WireViewIdentity.Id:
                    devices.Add(new(id.PluginId, id.DeviceId, _liveNames.GetValueOrDefault((id.PluginId, id.DeviceId), "WireView Pro II"), id.DeviceId,
                        session.FindWireView(id.DeviceId) is null ? [] : [PluginCapability.DeviceConfigurationRead]));
                    break;
                case MsiIdentity.Id:
                    devices.Add(new HardwareDevice(id.PluginId, id.DeviceId, _liveNames.GetValueOrDefault((id.PluginId, id.DeviceId), "MSI PSU"),
                        id.DeviceId, []) { Connectors = ["1", "2"] });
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

    public SensorSnapshot ProbeSnapshot(HardwareInventory inventory, string address, int second, int watts, DateTimeOffset observed)
    {
        var workstation = session.Workstation;
        var readings = new List<SensorReading>();

        foreach (var device in inventory.Devices)
        {
            switch (device.PluginId)
            {
                case NvidiaIdentity.Id:
                    {
                        readings.Add(new(new(NvidiaIdentity.Id, device.DeviceId, SensorComponent.GpuBoard, SensorMetric.Power),
                            SensorUnit.Watts, device.DeviceId == address ? watts : 30, observed));

                        break;
                    }
                case WireViewIdentity.Id:
                    {
                        var gpu = workstation.FindWireViewGpu(device.DeviceId);
                        AddCurrent(SensorComponent.GpuConnector, null, gpu?.Id ?? _liveConnections.GetValueOrDefault(new(device.PluginId, device.DeviceId, null)));

                        break;
                    }
                case MsiIdentity.Id:
                    {
                        for (var index = 0; index < device.Connectors.Length; index++)
                        {
                            var connector = device.Connectors[index];
                            var gpu = device.DeviceId == "debug-psu"
                                ? workstation.Cards.FirstOrDefault(item => item.Slot == index + 1 && item.Connected)?.Device.Id
                                : _liveConnections.GetValueOrDefault(new(device.PluginId, device.DeviceId, connector));

                            AddCurrent(SensorComponent.PsuConnector, connector, gpu);
                        }

                        break;
                    }
            }

            continue;

            void AddCurrent(SensorComponent component, string? connector, string? gpuId)
            {
                var load = gpuId == address ? watts - 30 : 0;
                var amps = gpuId is null ? 0 : 1.8 + (load * (connector is null ? 0.08 : 0.07)) + (Math.Sin(second) * 0.1);

                readings.Add(new(new(device.PluginId, device.DeviceId, component, SensorMetric.Current, ConnectorId: connector),
                    SensorUnit.Amperes, amps, observed));
            }
        }

        return new(1, second, observed, [.. readings], [], []);
    }

    private readonly HashSet<string> _editedMeters = [];

    public (string Id, string Name)? AttachedGpu(string address) =>
        _editedMeters.Contains(address) ? null : session.Workstation.FindWireViewGpu(address);

    public async Task<AssociationOverview> SaveAssociationsAsync(HardwareAssociations changes, CancellationToken token)
    {
        var overview = await GetAssociationsAsync(token);
        var saved = _associations.ValidateChanges(overview.Inventory, changes, clock.GetUtcNow());
        foreach (var link in _associations.Links.Concat(saved.Links).Where(link => link.Source.PluginId == WireViewIdentity.Id))
        {
            _editedMeters.Add(link.Source.HardwareId);
        }

        _associations = saved;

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
