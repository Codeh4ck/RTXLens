using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private async Task<WorkstationResult> ExecuteOnceAsync(FleetPeer manager, WorkstationCommand command, DateTimeOffset? expires, CancellationToken token)
    {
        if (expires is not { } until || until <= DateTimeOffset.UtcNow || until > DateTimeOffset.UtcNow.AddSeconds(10))
        {
            _actions.Audit(manager, command, "Expired");
            return new(command.Id, CommandOutcome.Rejected, "The command expired. Check the clocks on both PCs.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);

        var remaining = until - DateTimeOffset.UtcNow;
        deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 0, 5000)));

        var persist = command.Action != WorkstationAction.ReadOptions;

        using (_fleetStateLock.EnterScope())
        {
            if (manager != State.Manager || !_options.AgentEnabled || !command.Allowed(manager.Permissions))
            {
                _actions.Audit(manager, command, "Denied");
                return new(command.Id, CommandOutcome.Rejected, "The workstation denied this command.");
            }

            if (persist && !_receipts.Reserve(manager.LinkId, command.Id))
            {
                _actions.Audit(manager, command, "Duplicate");
                return new(command.Id, CommandOutcome.Rejected, "Duplicate command. Nothing was repeated.");
            }
        }

        var result = await _actions.ExecuteAsync(manager, command, deadline.Token);
        if (persist)
        {
            using (_fleetStateLock.EnterScope())
            {
                _receipts.Complete(manager.LinkId, result);
            }
        }

        return result;
    }

    private FleetActivity? ActionAcknowledgment(FleetActivity item, WorkstationReport report)
    {
        if (item.Command is not { WarningEpisodeId: { } episode } trace
            || (Workstation(item.LinkId).Permissions & (FleetPermissions.Monitor | FleetPermissions.Notifications)) == 0)
        {
            return null;
        }

        if (trace.Outcome != CommandOutcome.Completed && trace is not { Action: WorkstationAction.Shutdown, Outcome: CommandOutcome.Requested })
        {
            return null;
        }

        if (report.Acknowledged.TryGetValue(episode, out var seen) ? seen : Archive.Acknowledged(item.LinkId, episode))
        {
            return null;
        }

        var warning = report.Latest?.Warnings.FirstOrDefault(w => w.EpisodeId == episode);
        return new FleetActivity(item.LinkId, DateTimeOffset.UtcNow, $"Acknowledged · {warning?.Title ?? item.Description}")
        {
            Category = "Acknowledgment", GpuId = item.GpuId, AcknowledgedEpisode = episode
        };
    }

    private void SaveOutcome(FleetActivity item, CommandOutcome outcome, bool recovered)
    {
        var trace = item.Command!;
        var now = DateTimeOffset.UtcNow;
        var pending = outcome == CommandOutcome.Unconfirmed;

        var updated = item with
        {
            Command = trace with
            {
                Outcome = outcome,
                InterruptedAt = pending ? now : recovered ? trace.InterruptedAt ?? item.Timestamp : null,
                ConfirmedAt = pending ? null : now
            }
        };

        var report = _reports[item.LinkId];
        try
        {
            var acknowledgment = ActionAcknowledgment(updated, report);
            Archive.UpdateCommand(updated, acknowledgment);

            if (acknowledgment?.AcknowledgedEpisode is { } acknowledged)
            {
                if (report.Acknowledged.ContainsKey(acknowledged))
                {
                    report.Acknowledged[acknowledged] = true;
                }

                AddActivity(acknowledgment);
            }
        }
        catch (IOException)
        {
            _issue = "Could not save a command outcome. Check Fleet storage.";
        }

        _activity.RemoveAll(other => other.LinkId == item.LinkId && other.Command?.Id == trace.Id);
        AddActivity(updated);

        if (pending)
        {
            report.Unconfirmed ??= updated;
            report.CheckMore = true;
        }
        else if (report.Unconfirmed?.Command?.Id == trace.Id)
        {
            report.Unconfirmed = null;

            if (recovered)
            {
                report.Unconfirmed = Archive.NextUnconfirmed(item.LinkId, 0, out _);
            }
        }
    }

    private Guid? Reconcile(FleetSessionMessage message, bool idle)
    {
        var link = message.LinkId;
        var report = _reports[link];

        if (report.Checking is { Command: { } trace } item)
        {
            report.Checking = null;

            if (item.Timestamp >= Cutoff && message.ReceiptId == trace.Id
                                         && message.Receipt is { } outcome && Enum.IsDefined(outcome) && outcome != CommandOutcome.Unconfirmed)
            {
                SaveOutcome(item, outcome, true);
            }
        }

        if (!idle || !report.CheckMore || _exchanges.ContainsKey(link))
        {
            return null;
        }

        var next = Archive.NextUnconfirmed(link, report.Cursor, out var cursor);
        report.Cursor = cursor;

        if (next is null)
        {
            report.CheckMore = false;
            return null;
        }

        report.Unconfirmed ??= next;
        report.Checking = next;

        return next.Command!.Id;
    }
}
