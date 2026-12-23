using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Warnings;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;

namespace RTXLens.Service.Services;

internal sealed partial class WarningPowerService
{
    private sealed record Binding(string GpuId, string HardwareId, string SourceId);

    private readonly Dictionary<string, Binding> _bindings = [];
    private readonly HashSet<string> _scanned = [];
    private readonly HashSet<string> _blocked = [];
    private AssociationOverview? _inventory;
    private DateTimeOffset _nextScan;


    private Demand[] Route(Frame frame, CancellationToken token)
    {
        var held = _leases.Values.SelectMany(lease => lease.WarningIds).ToHashSet();

        var outstanding = frame.Demands
            .Where(item => item.Phase is not null)
            .Select(item => item.Id)
            .Concat(held).
            ToHashSet();

        foreach (var id in _bindings.Keys.Where(id => !outstanding.Contains(id)).ToArray())
        {
            _bindings.Remove(id);
        }

        _blocked.IntersectWith(outstanding);

        var episodes = frame.Demands
            .Where(item => item is { Phase: WarningPhase.Active, Episode: not null })
            .Select(item => item.Episode!)
            .ToHashSet();

        foreach (var item in frame.Demands.Where(item => item.Phase is null && held.Contains(item.Id) && item.Source.PluginId is WireViewIdentity.Id or MsiIdentity.Id))
        {
            episodes.Add("clear/" + item.Id);
        }

        _scanned.IntersectWith(episodes);

        var now = clock.GetUtcNow();
        if (episodes.Count > 0 && (!_scanned.IsSupersetOf(episodes) || (_blocked.Count > 0 && now >= _nextScan)))
        {
            _scanned.UnionWith(episodes);
            _nextScan = now.AddSeconds(5);

            try
            {
                _inventory = hardware.Read(token);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _inventory = null;
                logger.LogWarning(error, "Could not verify hardware for GPU protection");
            }
        }
        else if (_inventory is not null || episodes.Count == 0)
        {
            _inventory = hardware.Latest;
        }

        var routed = new List<Demand>();
        HashSet<MonitorSource>? automatic = null;

        foreach (var demand in frame.Demands)
        {
            var binding = _bindings.GetValueOrDefault(demand.Id);
            if (demand.Phase == WarningPhase.Active)
            {
                var target = _inventory is null ? null : Resolve(_inventory, demand, frame, ref automatic);
                if (target is null || (binding is not null && binding != target))
                {
                    const string reason = "Cannot verify the GPU for this warning. Review the device, connector and target in Hardware associations.";
                    if (_blocked.Add(demand.Id))
                    {
                        Log("target-unavailable", reason, $"{demand.Source.PluginId} · {demand.Source.DeviceId} · {demand.Source.ConnectorId}", LogLevel.Warning);
                    }

                    if (demand.Mobile is { } mobile)
                    {
                        mobile.Result = new("failed", Message: reason);
                    }

                    if (binding is not null)
                    {
                        routed.Add(Assign(demand with { Phase = WarningPhase.Unavailable }, binding));
                    }

                    continue;
                }

                _blocked.Remove(demand.Id);
                _bindings[demand.Id] = binding = target;
            }

            if (binding is not null)
            {
                if (demand.Phase is null && held.Contains(demand.Id) && demand.Source.PluginId is WireViewIdentity.Id or MsiIdentity.Id)
                {
                    var (plugin, device, _) = demand.Source;
                    if (_inventory is null || _inventory.Inventory.UnavailablePlugins.Contains(plugin)
                                           || !_inventory.Inventory.Devices.Any(item => item.PluginId == plugin && item.DeviceId == device && item.HardwareId == binding.SourceId))
                    {
                        if (_blocked.Add(demand.Id))
                        {
                            Log("source-changed", "Cannot confirm recovery from the original monitor. Keeping the GPU limit.", device, LogLevel.Warning);
                        }

                        continue;
                    }

                    _blocked.Remove(demand.Id);
                }

                routed.Add(Assign(demand, binding));
            }
        }

        return [.. routed];

        static Demand Assign(Demand demand, Binding binding) => demand with
        {
            Reaction = demand.Reaction with { GpuId = binding.GpuId },
            HardwareId = binding.HardwareId
        };
    }

    private static Binding? Resolve(AssociationOverview overview, Demand demand, Frame frame, ref HashSet<MonitorSource>? automatic)
    {
        var (plugin, device, connector) = demand.Source;
        var inventory = overview.Inventory;

        if (inventory.MachineId != overview.Settings.MachineId || inventory.UnavailablePlugins.Contains(plugin)
            || inventory.UnavailablePlugins.Contains(NvidiaIdentity.Id))
        {
            return null;
        }

        var gpus = inventory.Devices.Where(item => item.PluginId == NvidiaIdentity.Id).ToArray();
        var requested = demand.Reaction.GpuId;
        var associated = requested == GpuPowerReaction.AssociatedGpu;

        if (plugin is AsusIdentity.Id or NvidiaIdentity.Id)
        {
            return (associated || requested == device)
                   && gpus.Where(item => item.DeviceId == device).ToArray() is [{ HardwareId: { } id } gpu]
                   && (plugin == NvidiaIdentity.Id || gpu.AdditionalPlugins.Contains(plugin))
                ? new(device, id, id)
                : null;
        }

        if (plugin is not (WireViewIdentity.Id or MsiIdentity.Id)
            || inventory.Devices.Where(item => item.PluginId == plugin && item.DeviceId == device).ToArray() is not
                [{ HardwareId: { } sourceId } monitor]
            || (plugin == MsiIdentity.Id ? connector is null || !monitor.Connectors.Contains(connector) : connector is not null))
        {
            return null;
        }

        var source = new MonitorSource(plugin, sourceId, connector);
        var links = overview.Settings.Links.Where(link => link.Source == source).ToArray();

        if (links.Length == 0)
        {
            if (associated)
            {
                automatic ??= overview.AutomaticSources(frame.Snapshot, frame.Snapshot?.Timestamp ?? default);

                if (!automatic.Contains(source))
                {
                    return null;
                }
            }

            return gpus is [{ HardwareId: { } onlyId, PreviousHardwareId: null } only] && monitor.PreviousHardwareId is null
                                                                                       && (associated || requested == only.DeviceId)
                                                                                       && !overview.Settings.Links.Any(link =>
                                                                                           link.Source.PluginId == plugin && link.GpuId is not null)
                ? new(only.DeviceId, onlyId, sourceId)
                : null;
        }

        return links is [{ GpuId: { } uuid }]
               && gpus.Where(item => item.HardwareId == uuid).ToArray() is [var match]
               && (associated || requested == match.DeviceId)
            ? new(match.DeviceId, uuid, sourceId)
            : null;
    }
}
