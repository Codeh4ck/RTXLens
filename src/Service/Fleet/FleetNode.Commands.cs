using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private readonly Dictionary<Guid, Exchange> _exchanges = [];

    private sealed class Exchange(WorkstationCommand command)
    {
        public WorkstationCommand Command { get; } = command;
        public FleetActivity? Activity { get; set; }
        public DateTimeOffset ExpiresAt { get; } = DateTimeOffset.UtcNow + ReportLifetime;
        public long Started { get; } = System.Diagnostics.Stopwatch.GetTimestamp();
        public bool Sent { get; set; }
        public TaskCompletionSource<WorkstationResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static string? CommandGpu(WorkstationCommand command) =>
        command.Action is WorkstationAction.LimitPower or WorkstationAction.RestorePower ? command.Target : null;

    public async Task<WorkstationResult> SendCommandAsync(Guid link, WorkstationCommand command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var episode = command.WarningEpisodeId;
        if (episode is not null)
        {
            command = command with { WarningEpisodeId = null };
        }

        var exchange = new Exchange(command);

        using (_fleetStateLock.EnterScope())
        {
            var peer = Workstation(link);

            if (!_sessions.ContainsKey(link) || !_reports.TryGetValue(link, out var report)
                                             || DateTimeOffset.UtcNow - report.ReceivedAt >= ReportLifetime
                                             || _stop.IsCancellationRequested)
            {
                _actions.Audit(peer, command, "Rejected · Offline or stale");
                return new(command.Id, CommandOutcome.Rejected, "Workstation offline or stale. Nothing was sent.");
            }

            if (!command.Allowed(peer.Permissions) || _exchanges.ContainsKey(link) || !_actions.Reserve(command.Id, outbound: true))
            {
                _actions.Audit(peer, command, "Rejected · Permission denied, duplicate request or workstation busy");
                return new(command.Id, CommandOutcome.Rejected, "Permission denied, duplicate request or workstation busy.");
            }

            if (command.Action != WorkstationAction.ReadOptions)
            {
                var warning = episode is null ? null : report.Latest?.Warnings.FirstOrDefault(w => w.EpisodeId == episode);
                if (warning is not null && !TargetsWarning(command, warning))
                {
                    warning = null;
                }

                var now = DateTimeOffset.UtcNow;
                var entry = new FleetActivity(link, now, WorkstationActions.Describe(command))
                {
                    Category = "Command", GpuId = CommandGpu(command) ?? warning?.GpuId,
                    Command = new(command.Id, command.Action, now) { WarningEpisodeId = warning?.EpisodeId }
                };

                if (!Archive.StartCommand(entry))
                {
                    _actions.Audit(peer, command, "Rejected · Duplicate request");
                    return new(command.Id, CommandOutcome.Rejected, "Duplicate request. Nothing was sent.");
                }

                exchange.Activity = entry;

                AddActivity(entry);
                _actions.Audit(peer, command, "Requested");
            }

            _exchanges.Add(link, exchange);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));

        await using var registration = deadline.Token.Register(() =>
        {
            using (_fleetStateLock.EnterScope())
            {
                if (_exchanges.GetValueOrDefault(link) == exchange)
                {
                    EndExchange(link);
                }
            }
        });

        return await exchange.Completion.Task;
    }

    private static bool TargetsWarning(WorkstationCommand command, FleetWarning warning) => command.Action switch
    {
        WorkstationAction.LimitPower or WorkstationAction.RestorePower => warning.GpuId is not null && warning.GpuId == command.Target,
        WorkstationAction.ClearFaults => warning.Source.PluginId == "wireview-pro2",
        WorkstationAction.SaveProfile => command.Profile is { } profile
                                         && profile.PluginId == warning.Source.PluginId
                                         && (profile.DeviceId is null || profile.DeviceId == warning.Source.DeviceId)
                                         && (profile.ConnectorId is null || profile.ConnectorId == warning.Source.ConnectorId),
        WorkstationAction.Shutdown or WorkstationAction.RunSafeguard => true,
        _ => false
    };

    private WorkstationCommand? ExchangeCommand(FleetSessionMessage heartbeat)
    {
        if (!_exchanges.TryGetValue(heartbeat.LinkId, out var exchange))
        {
            return null;
        }

        if (exchange.Sent)
        {
            var result = heartbeat.Result;

            EndExchange(heartbeat.LinkId, result is { Message.Length: > 0 and <= 512 }
                && result.Id == exchange.Command.Id && Enum.IsDefined(result.Outcome)
                && (result.Options is null || (exchange.Command.Action == WorkstationAction.ReadOptions && ValidOptions(result.Options)))
                ? result : null);

            return null;
        }

        if (heartbeat.Challenge == Guid.Empty || DateTimeOffset.UtcNow >= exchange.ExpiresAt || !exchange.Command.Allowed(heartbeat.Permissions)
                                              || System.Diagnostics.Stopwatch.GetElapsedTime(exchange.Started) >= ReportLifetime)
        {
            EndExchange(heartbeat.LinkId);
            return null;
        }

        exchange.Sent = true;
        return exchange.Command;
    }

    private static bool ValidOptions(WorkstationOptions options) =>
        options is { Gpus.Length: <= 128, WireViews.Length: <= 256, Profiles.Length: <= 48, Sources.Length: <= 512, Actions.Length: <= 32 }
        && options.Gpus.All(gpu => gpu is { HardwareId.Length: > 0, Name.Length: > 0, DeviceId.Length: > 0, Minimum: > 0 } && gpu.Current >= gpu.Minimum)
        && options.WireViews.All(device => device is { HardwareId.Length: > 0, DeviceId.Length: > 0 })
        && options.Sources.All(source => source is { PluginId.Length: > 0, DeviceId.Length: > 0 })
        && (options.Sources.Length == 0 || options.Defaults?.IsValid() == true)
        && options.Profiles.All(profile => profile is { Id.Length: > 0, Name.Length: > 0, PluginId.Length: > 0 } && profile.Limits?.IsValid() != false)
        && options.Actions.All(action => action is { Name.Length: > 0, Connector: 1 or 2 } && action.Id != Guid.Empty);

    private void EndExchange(Guid link, WorkstationResult? result = null)
    {
        if (!_exchanges.Remove(link, out var exchange))
        {
            return;
        }

        var command = exchange.Command;
        result ??= exchange.Sent
            ? new(command.Id, CommandOutcome.Unconfirmed, "No confirmation from the Agent. Check the workstation before retrying.")
            : new(command.Id, CommandOutcome.Rejected, "Connection interrupted. Nothing was sent.");

        if (exchange.Activity is { } item)
        {
            if (item.Timestamp >= Cutoff)
            {
                SaveOutcome(item, result.Outcome, false);
            }

            _actions.Audit(Workstation(link), command, result.Outcome.ToString());
        }

        exchange.Completion.TrySetResult(result);
    }
}
