using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Warnings;
using RTXLens.Plugins.GenericNvidia.Contracts;

namespace RTXLens.Service.Services;

internal sealed partial class WarningPowerService
{
    private sealed record RemotePower(WorkstationCommand Command, CancellationToken Token)
    {
        public TaskCompletionSource<WorkstationResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private RemotePower? _remotePower;

    public RemoteGpuLimit[] RemoteTargets()
    {
        var limits = new List<RemoteGpuLimit>();
        foreach (var gpu in discovery.GetCachedDevices())
        {
            try
            {
                using var driver = _openControl(gpu.Id);
                var range = driver.Read();

                if (driver.HardwareId is { Length: > 0 } id)
                {
                    var held = Held.SingleOrDefault(item => item.GpuId == gpu.Id && item.Applied == range.Requested && !item.Restoring);
                    limits.Add(new(id, gpu.Id, gpu.Name, range.Minimum, range.Requested, held?.Original));
                }
            }
            catch (Exception error)
            {
                logger.LogDebug(error, "Cannot read power range for {Gpu}", gpu.Id);
            }
        }

        return [.. limits];
    }

    public async Task<WorkstationResult> ChangeRemotePowerAsync(WorkstationCommand command, CancellationToken token)
    {
        var request = new RemotePower(command, token);

        if (Interlocked.CompareExchange(ref _remotePower, request, null) is not null)
        {
            return new(command.Id, CommandOutcome.Rejected, "Power control is busy.");
        }

        try
        {
            return await request.Completion.Task.WaitAsync(token);
        }
        finally
        {
            Interlocked.CompareExchange(ref _remotePower, null!, request);
        }
    }

    private void ProcessRemotePower(RemotePower request, Frame frame, Demand[] routed)
    {
        var command = request.Command;

        try
        {
            request.Token.ThrowIfCancellationRequested();

            var restore = command.Action == WorkstationAction.RestorePower;

            if (_journalFailed || !StillCurrent(frame)
                               || command.Target is not { Length: > 0 } id
                               || RemoteTargets().Where(item => item.HardwareId == id).ToArray() is not [var gpu]
                               || command.ExpectedLimit != gpu.Current
                               || command.Milliwatts is not { } target
                               || routed.Any(d => d.Reaction.GpuId == gpu.DeviceId && d.Phase is not null)
                               || (restore ? target != gpu.Original : target < gpu.Minimum || target >= gpu.Current || gpu.Original.HasValue))
            {
                Finish(CommandOutcome.Rejected, "GPU, limit or protection state changed. Refresh and check local warnings.");
                return;
            }

            var device = gpu.DeviceId;
            if ((restore && (!_leases.TryGetValue(device, out var saved) || saved.HardwareId != id || !saved.Confirmed)) || (!restore && _leases.ContainsKey(device)))
            {
                Finish(CommandOutcome.Rejected, "The saved power limit changed. Refresh first.");
                return;
            }

            request.Token.ThrowIfCancellationRequested();

            var demands = restore
                ? routed
                :
                [
                    .. routed, new("fleet/" + command.Id, new(device, target, false), WarningPhase.Active,
                        new(NvidiaIdentity.Id, device, null), null, HardwareId: id)
                ];

            Process(device, frame, demands, request);

            if (_sessions.TryGetValue(device, out var driver) && driver.HardwareId == id && driver.Read().Requested == target)
            {
                Finish(CommandOutcome.Completed, $"Driver confirmed the configured limit of {Watts(target)}.");
                return;
            }

            Finish(CommandOutcome.Unconfirmed, "Driver did not confirm the requested limit. Check GPU protection on the Agent.");
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Remote GPU action could not be verified");
            Finish(CommandOutcome.Unconfirmed, "Power change unconfirmed. Check the Agent event log.");
        }

        return;

        void Finish(CommandOutcome outcome, string message) => request.Completion.TrySetResult(new(command.Id, outcome, message));
    }
}