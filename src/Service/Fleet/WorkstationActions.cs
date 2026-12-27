using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Fleet;
using RTXLens.Core.Configuration;
using RTXLens.Core.Diagnostics;
using RTXLens.Core.Plugins;
using RTXLens.Plugins.WireView;
using RTXLens.Service.Configuration;
using RTXLens.Service.Services;

namespace RTXLens.Service.Fleet;

internal sealed partial class WorkstationActions(
    DeviceWarningProfileStore profiles,
    SettingsProfileResolver settings,
    IRuntimeConfiguration configuration,
    WarningPowerService power,
    HardwareInventoryService inventory,
    PluginRuntimeManager runtime,
    IWarningShutdown shutdown,
    ILogger<WorkstationActions> logger)
{
    private readonly Lock _requestIdsLock = new();
    private readonly HashSet<(Guid Id, bool Outbound)> _recent = [];
    private readonly Queue<(Guid Id, bool Outbound)> _order = [];

    public bool Reserve(Guid id, bool outbound)
    {
        using (_requestIdsLock.EnterScope())
        {
            if (!_recent.Add((id, outbound)))
            {
                return false;
            }

            _order.Enqueue((id, outbound));

            if (_order.Count > 4096)
            {
                _recent.Remove(_order.Dequeue());
            }

            return true;
        }
    }

    public static string Describe(WorkstationCommand command) => command.Action switch
    {
        WorkstationAction.SaveProfile => $"Save warning profile · {command.Profile?.Name}",
        WorkstationAction.ClearFaults => $"Clear WireView faults · {command.Target}",
        WorkstationAction.LimitPower => $"Limit GPU power · {command.Target} · {command.Milliwatts / 1000m:0.###} W",
        WorkstationAction.RestorePower => $"Restore GPU power · {command.Target} · {command.Milliwatts / 1000m:0.###} W",
        WorkstationAction.RunSafeguard => $"Run Safeguard+ · {command.Target}",
        WorkstationAction.Shutdown => "Shut down PC",
        WorkstationAction.SendTest => "Send test notification",
        WorkstationAction.ReadOptions => "Read available actions",
        _ => "Invalid action"
    };

    public void Audit(FleetPeer peer, WorkstationCommand command, string outcome) =>
        logger.LogActivity(LogLevel.Information, "fleet.action", "Fleet",
            $"{Describe(command)} · {outcome} · {command.Id:N}", $"{peer.Name} · {peer.LinkId:N}");

    public async Task<WorkstationResult> ExecuteAsync(FleetPeer manager, WorkstationCommand command, CancellationToken token)
    {
        var id = command.Id;

        if (manager.Connection != FleetConnection.Connected || !command.Allowed(manager.Permissions)
                                                            || command.Target is { Length: > 512 }
                                                            || !Reserve(id, outbound: false))
        {
            Audit(manager, command, "Rejected");
            return new(id, CommandOutcome.Rejected, "Agent denied the action or already received this request.");
        }

        WorkstationResult result;
        try
        {
            token.ThrowIfCancellationRequested();

            if (command.Action == WorkstationAction.ReadOptions)
            {
                return new(id, CommandOutcome.Completed, "Available actions", Options(manager, token));
            }

            Audit(manager, command, "Received");

            token.ThrowIfCancellationRequested();

            switch (command.Action)
            {
                case WorkstationAction.SaveProfile when command.Profile is { } draft:
                    profiles.SaveFromManager(draft, command.Original);
                    result = new(id, CommandOutcome.Completed, "Profile saved on the Agent.");
                    break;
                case WorkstationAction.LimitPower or WorkstationAction.RestorePower:
                    result = await power.ChangeRemotePowerAsync(command, token);
                    break;
                case WorkstationAction.ClearFaults:
                    result = await ClearFaultsAsync(command, token);
                    break;
                case WorkstationAction.RunSafeguard:
                    result = RunSafeguard(manager, command, token);
                    break;
                case WorkstationAction.SendTest:
                    result = new(id, CommandOutcome.Completed, "Test notification from " + Environment.MachineName);
                    break;
                case WorkstationAction.Shutdown:
                    result = shutdown.Request() switch
                    {
                        ShutdownOutcome.Accepted => new(id, CommandOutcome.Requested, "Windows accepted the shutdown request."),
                        ShutdownOutcome.Unconfirmed => new(id, CommandOutcome.Unconfirmed, "Windows did not confirm shutdown."),
                        _ => new(id, CommandOutcome.Rejected, "Windows declined shutdown.")
                    };
                    break;
                default:
                    result = new(id, CommandOutcome.Rejected, "Invalid action or target.");
                    break;
            }
        }
        catch (ArgumentException error) when (command.Action == WorkstationAction.SaveProfile)
        {
            result = new(id, CommandOutcome.Rejected, error.Message);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Unable to verify workstation action {Action}", command.Action);
            result = new(id, CommandOutcome.Unconfirmed, "Action unconfirmed. Check the Agent event log before retrying.");
        }

        Audit(manager, command, result.Outcome.ToString());
        return result;
    }

    private WorkstationOptions Options(FleetPeer manager, CancellationToken token)
    {
        var rights = manager.Permissions;
        var catalog = rights.HasFlag(FleetPermissions.EditProfiles) ? profiles.Catalog(settings.Automatic, configuration.Current.Configuration) : null;

        return new()
        {
            Profiles = catalog is null ? [] : [.. catalog.Profiles.Select(DeviceWarningProfileStore.ForManager)],
            Defaults = catalog?.Defaults,
            Sources = catalog?.Targets ?? [],
            Gpus = (rights & (FleetPermissions.LimitPower | FleetPermissions.RestorePower)) != 0 ? power.RemoteTargets() : [],
            WireViews = rights.HasFlag(FleetPermissions.ClearFaults) ? WireViews(token) : [],
            Actions = rights.HasFlag(FleetPermissions.ApprovedActions)
                ? [.. Safeguards().Where(action => manager.ApprovedBindings.Contains(action.Id))]
                : []
        };
    }

    private RemoteWireView[] WireViews(CancellationToken token) =>
    [
        .. inventory.Discover(token).Devices
            .Where(device => device is { PluginId: WireViewPlugin.PluginId, HardwareId.Length: > 0 }
                             && device.Capabilities.Contains(PluginCapability.DeviceConfigurationRead))
            .Select(device => new RemoteWireView(device.HardwareId!, device.DeviceId))
    ];

    private async Task<WorkstationResult> ClearFaultsAsync(WorkstationCommand command, CancellationToken token)
    {
        var id = command.Id;
        if (WireViews(token).SingleOrDefault(device => device.HardwareId == command.Target) is not { } target)
        {
            return new(id, CommandOutcome.Rejected, "Selected WireView unavailable.");
        }

        return await runtime.ExecuteAsync(WireViewPlugin.PluginId, plugin =>
        {
            var reader = ((WireViewPlugin)plugin).Reader.FindDevice(target.DeviceId);
            if (reader is null || reader.ReadIdentifiedConfig()?.HardwareId != target.HardwareId)
            {
                return new WorkstationResult(id, CommandOutcome.Rejected, "WireView identity changed.");
            }

            token.ThrowIfCancellationRequested();

            return reader.ClearIdentifiedFaults(target.HardwareId) && reader.TryReadSensors(token) is { FaultLog: 0, FaultStatus: 0 }
                && reader.ReadIdentifiedConfig()?.HardwareId == target.HardwareId
                ? new(id, CommandOutcome.Completed, "WireView reports no remaining faults.")
                : new(id, CommandOutcome.Unconfirmed, "Could not verify a clean fault status and log. Inspect the device.");
        }, token);
    }
}
