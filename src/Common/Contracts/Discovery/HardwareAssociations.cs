using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;

namespace RTXLens.Contracts.Discovery;

public sealed record MonitorSource(string PluginId, string HardwareId, string? ConnectorId);
public sealed record HardwareLink(MonitorSource Source, string? GpuId, string Method, DateTimeOffset ConfirmedAt);
public sealed record GpuAlias(string HardwareId, string Name);

public sealed record HardwareAssociations(Guid MachineId, long Revision, HardwareLink[] Links, GpuAlias[] Names)
{
    public static HardwareAssociations Empty(Guid machineId) => new(machineId, 0, [], []);

    public HardwareAssociations ValidateChanges(HardwareInventory inventory, HardwareAssociations changes, DateTimeOffset now)
    {
        if (changes.MachineId != inventory.MachineId || MachineId != inventory.MachineId || changes.Revision != Revision)
        {
            throw new ArgumentException("Hardware associations changed. Refresh before saving.");
        }

        if (changes.Links is not { Length: <= 256 } || changes.Names is not { Length: <= 128 })
        {
            throw new ArgumentException("Invalid hardware associations.");
        }

        var sources = new HashSet<MonitorSource>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var links = new List<HardwareLink>();

        foreach (var link in changes.Links)
        {
            if (link?.Source is not { } source || !sources.Add(source) || string.IsNullOrWhiteSpace(source.HardwareId))
            {
                throw new ArgumentException("Assign each monitor or PSU connector only once.");
            }

            var previous = Links.FirstOrDefault(item => item.Source == source);
            if (previous == link)
            {
                links.Add(previous);
                continue;
            }

            var device = inventory.Devices.SingleOrDefault(item => item.PluginId == source.PluginId && item.HardwareId == source.HardwareId);
            if (device is null || !(source is { PluginId: "wireview-pro2", ConnectorId: null }
                                    || (source is { PluginId: "msi-psu", ConnectorId: not null } && device.Connectors.Contains(source.ConnectorId))))
            {
                throw new ArgumentException("The selected monitoring device or connector is no longer available.");
            }

            if (link.GpuId is null ? link.Method != "Unused" : !IsGpu(link.GpuId) || link.Method is not ("Manual" or "Automatic" or "Observed"))
            {
                throw new ArgumentException("Select an available GPU or mark this source unused.");
            }

            links.Add(link with { ConfirmedAt = now });
        }

        return changes.Names.Any(alias =>
            string.IsNullOrWhiteSpace(alias.HardwareId)
            || !names.Add(alias.HardwareId)
            || (!Names.Contains(alias) && !IsGpu(alias.HardwareId)) || string.IsNullOrWhiteSpace(alias.Name)
            || alias.Name.Length > 40 || alias.Name.Any(char.IsControl))
            ? throw new ArgumentException("Use one name of up to 40 characters for each available GPU.")
            : new(MachineId, checked(Revision + 1), [.. links], changes.Names);

        bool IsGpu(string id) => !string.IsNullOrWhiteSpace(id) && inventory.Devices.Any(item => item.PluginId == "generic-nvidia" && item.HardwareId == id);
    }
}

public sealed record AssociationOverview(HardwareInventory Inventory, HardwareAssociations Settings, DisplayIdentification[] Displays)
{
    public HardwareDevice? Resolve(string pluginId, string address, string? connector = null)
    {
        var device = Inventory.Devices.FirstOrDefault(item => item.PluginId == pluginId && string.Equals(item.DeviceId, address, StringComparison.OrdinalIgnoreCase));

        if (device?.HardwareId is not { } id)
        {
            return null;
        }

        var source = new MonitorSource(pluginId, id, connector);
        var link = Settings.Links.FirstOrDefault(item => item.Source == source);

        return link?.GpuId is { } gpu
            ? Inventory.Devices.FirstOrDefault(item => item.PluginId == "generic-nvidia" && item.HardwareId == gpu)
            : null;
    }

    public HashSet<MonitorSource> AutomaticSources(SensorSnapshot? snapshot, DateTimeOffset now)
    {
        var inventory = Inventory;
        var gpus = inventory.Devices.Where(device => device.PluginId == "generic-nvidia").ToArray();
        HashSet<MonitorSource> matches = [];

        if (snapshot is null || gpus is not [{ HardwareId: not null, PreviousHardwareId: null }]
            || inventory.UnavailablePlugins.Contains("generic-nvidia"))
        {
            return matches;
        }

        var currents = snapshot.AllSensors().Where(item => item is
        {
            Identity: { Component: SensorComponent.GpuConnector or SensorComponent.PsuConnector, Metric: SensorMetric.Current },
            Quality: ReadingQuality.Valid, Value: >= 0 and < double.PositiveInfinity
        } && item.ObservedAt <= now && now - item.ObservedAt < TimeSpan.FromSeconds(5)).ToArray();

        foreach (var plugin in new[] { "wireview-pro2", "msi-psu" })
        {
            var monitors = inventory.Devices.Where(device => device.PluginId == plugin).ToArray();
            if (monitors is not [{ HardwareId: { } id, PreviousHardwareId: null } monitor] || inventory.UnavailablePlugins.Contains(plugin))
            {
                continue;
            }

            var readings = currents.Where(item => item.Identity.PluginId == plugin && item.Identity.DeviceId == monitor.DeviceId).ToArray();
            var connectors = plugin == "msi-psu" ? monitor.Connectors : new string?[] { null };

            if (readings.Length != connectors.Length || !readings.Select(item => item.Identity.ConnectorId).ToHashSet().SetEquals(connectors)
                || readings.Where(item => item.Value > 0.1).ToArray() is not [var active])
            {
                continue;
            }

            var source = new MonitorSource(plugin, id, active.Identity.ConnectorId);
            if (!Settings.Links.Any(link => link.Source == source || (link.Source.PluginId == plugin && link.GpuId is not null)))
            {
                matches.Add(source);
            }
        }

        return matches;
    }

    public string GpuName(HardwareDevice gpu) => Settings.Names.FirstOrDefault(alias => alias.HardwareId == gpu.HardwareId)?.Name ?? gpu.Name;
}

public sealed record IdentificationRequest(Guid? Session, bool Stop = false);
public sealed record IdentificationGpu(string DeviceId, string? HardwareId, Sensors.SensorReading[] Readings);
public sealed record IdentificationFrame(Guid Session, IdentificationGpu[] Gpus);

public sealed record DisplayRequest(string HardwareId, int Color, bool Rotate = false);
public sealed record DisplayIdentification(string HardwareId, string Cue, DateTimeOffset ExpiresAt, string? Error = null);
