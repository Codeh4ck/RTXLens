using System.Collections.Concurrent;
using System.Text.Json;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Mobile;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Contracts.Warnings;
using RTXLens.Core.Diagnostics;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Service.Configuration;
using RTXLens.Warnings;

namespace RTXLens.Service.Services;

internal sealed record PowerLease(
    string GpuId,
    uint Original,
    uint Applied,
    string[] WarningIds,
    bool Manual,
    uint? PreviousApplied = null,
    uint? OriginalEnforced = null,
    bool Confirmed = false,
    bool Restoring = false,
    bool RestoreNeedsEnforced = false,
    string? HardwareId = null)
{
    public bool IsUnrelatedSetting(uint configured) => configured != Original && configured != Applied && configured != PreviousApplied;

    public bool ReductionVisible(uint configured, uint? enforced) => configured == Applied || (enforced == Applied && OriginalEnforced != Applied);

    public bool RestorationVisible(uint configured, uint? enforced) =>
        configured == Original && (enforced is { } watts
            ? watts > Applied || (!RestoreNeedsEnforced && watts == OriginalEnforced)
            : !RestoreNeedsEnforced);
}

internal sealed record PowerJournal(DateTimeOffset Boot, PowerLease[] Leases);

internal sealed partial class WarningPowerService(
    RuntimeConfigurationFile configuration,
    ProfileGpuDiscovery discovery,
    TimeProvider clock,
    ILogger<WarningPowerService> logger,
    IWarningHardware hardware,
    Func<string, INvidiaPowerControl>? openControl = null) : BackgroundService
{
    private sealed class MobileDemand(string key, string instance, WarningState warning, GpuPowerReaction reaction)
    {
        public string Key { get; } = key;
        public string Instance { get; } = instance;
        public string Episode { get; } = warning.EpisodeId;
        public Source Source { get; } = new(warning.PluginId, warning.DeviceId, warning.ConnectorId);
        public GpuPowerReaction Reaction { get; } = reaction;
        public volatile MobileWarningActionResult Result = new("requested");
        public volatile bool MayHaveWritten;
    }

    private sealed record Source(string PluginId, string DeviceId, string? ConnectorId);

    private sealed record Demand(
        string Id,
        GpuPowerReaction Reaction,
        WarningPhase? Phase,
        Source Source,
        string? Episode,
        MobileDemand? Mobile = null,
        string? HardwareId = null);

    private sealed record Frame(long Time, Demand[] Automatic, WarningSnapshot Warnings, Demand[] Demands, SensorSnapshot? Snapshot);

    private readonly string _path = Path.Combine(Path.GetDirectoryName(configuration.Path)!, "warning-power-limits.json");
    private readonly DateTimeOffset _boot = clock.GetUtcNow() - TimeSpan.FromMilliseconds(Environment.TickCount64);
    private readonly Dictionary<string, PowerLease> _leases = [];
    private readonly Dictionary<string, INvidiaPowerControl> _sessions = [];
    private readonly Func<string, INvidiaPowerControl> _openControl = openControl ?? NvmlPowerControl.Open;
    private readonly Dictionary<string, DateTimeOffset> _retry = [];
    private readonly HashSet<string> _alreadyBelow = [];
    private readonly Dictionary<string, HashSet<string>> _overridden = [];
    private readonly ConcurrentDictionary<string, byte> _restore = new();
    private readonly Lock _warningFramesLock = new();
    private readonly Dictionary<string, MobileDemand> _mobile = [];

    private volatile Frame? _latest;
    private volatile HeldGpuLimit[] _held = [];
    private volatile bool _journalFailed;

    private long _driverGeneration;

    public HeldGpuLimit[] Held => _held;

    public PowerTarget[] Targets()
    {
        var targets = new List<PowerTarget>();
        foreach (var gpu in discovery.GetCachedDevices())
        {
            try
            {
                using var control = _openControl(gpu.Id);

                var range = control.Read();
                targets.Add(new(gpu.Id, gpu.Name, range.Minimum, range.Maximum));
            }
            catch (Exception error)
            {
                logger.LogDebug(error, "Power limit unavailable for {Gpu}", gpu.Id);
            }
        }

        return [.. targets];
    }

    public void RequestRestore(string gpu)
    {
        if (Held.All(item => item.GpuId != gpu))
        {
            throw new ArgumentException("No RTX Lens power limit is held on this GPU.");
        }

        _restore[gpu] = 0;
    }

    public void Observe(DeviceWarningProfile[] profiles, IReadOnlyList<ConfiguredWarning> observations, WarningSnapshot warnings,
        SensorSnapshot? snapshot = null)
    {
        var states = warnings.States.ToDictionary(w => w.Id);

        var demands = new List<Demand>();
        foreach (var profile in profiles.Where(p => p is { Enabled: true, PowerReduction: not null }))
        {
            var reaction = profile.PowerReduction!;

            demands.AddRange(
                from configured in observations.Where(w => w.Observation.ProfileId == profile.Id)
                select configured.Observation
                into observation
                let state = states.GetValueOrDefault(observation.Id)
                let phase = state?.Phase ?? (observation is { Available: true, Active: false } ? null : WarningPhase.Unavailable)
                select new Demand(observation.Id, reaction, phase, new(observation.PluginId, observation.DeviceId, observation.ConnectorId), state?.EpisodeId));
        }

        using (_warningFramesLock.EnterScope())
        {
            var active = warnings.States.Select(warning => warning.EpisodeId).ToHashSet(StringComparer.Ordinal);

            foreach (var request in _mobile.Values.Where(request =>
                         (request.Instance != warnings.InstanceId || !active.Contains(request.Episode))
                         && Held.All(lease => lease.GpuId != request.Reaction.GpuId)).ToArray())
            {
                _mobile.Remove(request.Key);
            }

            PublishFrame(clock.GetTimestamp(), [.. demands], warnings, snapshot);
        }
    }

    public WarningState? ActiveMobileWarning(string? instance, string? episode)
    {
        var frame = _latest;

        return frame is not null && frame.Warnings.InstanceId == instance
                                 && clock.GetElapsedTime(frame.Time) <= TimeSpan.FromSeconds(2)
            ? frame.Warnings.States.FirstOrDefault(warning => warning.EpisodeId == episode && warning.Phase == WarningPhase.Active
                                                                                           && !warning.TypeId.StartsWith("debug/",
                                                                                               StringComparison.OrdinalIgnoreCase))
            : null;
    }

    public static bool MatchesMobileGpu(WarningState warning, string gpu) =>
        warning.PluginId is not (AsusIdentity.Id or NvidiaIdentity.Id) || warning.DeviceId == gpu;

    public MobileWarningActionResult RequestMobilePower(Guid phone, string instance, string episode, string gpu, uint milliwatts,
        bool statusOnly = false)
    {
        using (_warningFramesLock.EnterScope())
        {
            if (_journalFailed)
            {
                return new("failed", Message: "GPU protection is unavailable. Check the RTX Lens event log.");
            }

            var warning = ActiveMobileWarning(instance, episode);
            if (warning is null)
            {
                return new("inactive", Message: "This warning is no longer active.");
            }

            if (!MatchesMobileGpu(warning, gpu) || (hardware.Latest?.Resolve(warning.PluginId, warning.DeviceId, warning.ConnectorId) is { } target && target.DeviceId != gpu))
            {
                return new("unavailable", Message: "This warning applies to a different GPU.");
            }

            var key = $"mobile/{phone:N}/{instance}/{episode}";
            if (_mobile.TryGetValue(key, out var existing))
            {
                return existing.Result;
            }

            if (statusOnly)
            {
                return new("inactive", Message: "This power request is no longer available.");
            }

            if (_mobile.Count >= 512)
            {
                return new("unavailable", Message: "The service has too many outstanding power requests.");
            }

            var request = new MobileDemand(key, instance, warning, new(gpu, milliwatts));
            _mobile.Add(key, request);

            var frame = _latest!;

            PublishFrame(frame.Time, frame.Automatic, frame.Warnings, frame.Snapshot);
            Log("mobile-cap-request", $"Paired phone requested a {Watts(milliwatts)} cap for {warning.Title}.", gpu, LogLevel.Warning);

            return request.Result;
        }
    }

    private void PublishFrame(long time, Demand[] automatic, WarningSnapshot warnings, SensorSnapshot? snapshot)
    {
        if (_mobile.Count == 0)
        {
            _latest = new(time, automatic, warnings, automatic, snapshot);
            return;
        }

        var phases = warnings.States.ToDictionary(warning => warning.EpisodeId, warning => warning.Phase);

        var mobile = _mobile.Values
            .Where(request => request.Result.State != "failed" || request.MayHaveWritten)
            .Select(request => new Demand(request.Key, request.Reaction,
                request.Instance == warnings.InstanceId
                    ? phases.TryGetValue(request.Episode, out var phase) ? phase : null
                    : WarningPhase.Unavailable, request.Source, request.Episode, request));

        _latest = new(time, automatic, warnings, [.. automatic, .. mobile], snapshot);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            if (File.Exists(_path))
            {
                var journal = JsonSerializer.Deserialize(await File.ReadAllTextAsync(_path, stoppingToken), AppJsonContext.Default.PowerJournal)
                              ?? throw new InvalidDataException("Empty power journal.");

                if ((journal.Boot - _boot).Duration() < TimeSpan.FromSeconds(3))
                {
                    foreach (var lease in journal.Leases)
                    {
                        if (lease.HardwareId is null)
                        {
                            Log("unknown-gpu", "The previous service did not record the GPU identity. Verify the power limit manually before enabling protection.",
                                lease.GpuId, LogLevel.Warning);

                            continue;
                        }

                        _leases.Add(lease.GpuId, lease with { Manual = true });
                    }
                }

                PublishHeld();
            }
        }
        catch (Exception error)
        {
            _journalFailed = true;

            logger.LogActivity(LogLevel.Error, "power.journal", "GPU protection",
                "Could not read the power-limit journal. GPU reactions are suspended.", exception: error);

            return;
        }

        try
        {
            await MonitorAsync(stoppingToken);
        }
        finally
        {
            foreach (var session in _sessions.Values)
            {
                session.Dispose();
            }
        }
    }

    private async Task MonitorAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var frame = _latest;
            if (frame is null || clock.GetElapsedTime(frame.Time) > TimeSpan.FromSeconds(2))
            {
                continue;
            }

            var generation = discovery.DriverGeneration;
            if (generation != _driverGeneration)
            {
                _driverGeneration = generation;
                _scanned.Clear();

                foreach (var gpu in _sessions.Keys.ToArray())
                {
                    CloseSession(gpu);
                }

                foreach (var lease in _leases.Values.ToArray())
                {
                    _leases[lease.GpuId] = lease with { Manual = true };
                }

                if (_leases.Count > 0)
                {
                    Log("driver-reset", "GPU driver session changed. Verify the held limits before manual restoration.", "NVIDIA");
                }
            }

            var routed = Route(frame, stoppingToken);

            if (Interlocked.Exchange<RemotePower?>(ref _remotePower, null) is { } request)
            {
                ProcessRemotePower(request, frame, routed);
            }

            var devices = routed
                .Where(d => d.Phase == WarningPhase.Active)
                .Select(d => d.Reaction.GpuId)
                .Concat(_leases.Keys)
                .Concat(_overridden.Keys)
                .Distinct()
                .ToArray();

            _alreadyBelow.IntersectWith(devices);

            foreach (var idle in _sessions.Keys.Except(devices).ToArray())
            {
                CloseSession(idle);
            }

            foreach (var gpu in devices)
            {
                if (_retry.GetValueOrDefault(gpu) > clock.GetUtcNow())
                {
                    continue;
                }

                try
                {
                    Process(gpu, frame, routed);
                    _retry.Remove(gpu);
                }
                catch (Exception error)
                {
                    CloseSession(gpu);

                    _retry[gpu] = clock.GetUtcNow().AddSeconds(10);

                    foreach (var demand in routed.Where(demand => demand.Reaction.GpuId == gpu))
                    {
                        if (demand.Mobile is { MayHaveWritten: false, Result.State: "requested" } mobile)
                        {
                            mobile.Result = new("failed",
                                Message: "The NVIDIA driver could not apply the power limit. Check the RTX Lens event log.");
                        }
                    }

                    logger.LogActivity(LogLevel.Warning, "power.failed", "GPU protection", error.Message, gpu);
                }
            }
        }
    }

    private void Process(string gpu, Frame frame, Demand[] routed, RemotePower? remote = null)
    {
        var restoreNow = remote?.Command.Action == Contracts.Fleet.WorkstationAction.RestorePower;
        var demands = routed.Where(d => d.Reaction.GpuId == gpu).ToArray();
        var active = demands.Where(d => d.Phase == WarningPhase.Active && d.Mobile?.Result.State != "failed").ToArray();

        if (_overridden.TryGetValue(gpu, out var suppressed))
        {
            suppressed.UnionWith(active.Select(d => d.Id));
            suppressed.IntersectWith(demands.Where(d => d.Phase is not null).Select(d => d.Id));

            if (suppressed.Count > 0)
            {
                SetMobileResult(active, new("failed", Message: "Another application changed the GPU power limit."));
                return;
            }

            _overridden.Remove(gpu);
        }

        _leases.TryGetValue(gpu, out var lease);
        if (active.Length == 0 && lease is null)
        {
            return;
        }

        if (!_sessions.TryGetValue(gpu, out var control))
        {
            control = _openControl(gpu);
            _sessions.Add(gpu, control);
        }

        var identity = lease is null ? active.FirstOrDefault()?.HardwareId : lease.HardwareId;
        if (identity is null || control.HardwareId != identity || active.Any(item => item.HardwareId != identity))
        {
            throw new InvalidOperationException(
                "GPU identity changed or is unavailable. Check hardware associations before applying or restoring a limit.");
        }

        var range = control.Read();

        if (remote is not null && (remote.Token.IsCancellationRequested || remote.Command.ExpectedLimit != range.Requested))
        {
            return;
        }

        if (lease is not null && lease.IsUnrelatedSetting(range.Requested))
        {
            _overridden[gpu] = [.. active.Select(d => d.Id)];

            Remove(gpu);
            SetMobileResult(active, new("failed", Message: "Another application changed the GPU power limit."));

            Log("external", $"Configured limit changed to {Watts(range.Requested)}. Released the saved {Watts(lease.Original)} restore target.", gpu);

            return;
        }

        var requestedRestore = _restore.TryRemove(gpu, out _) || restoreNow;

        switch (lease)
        {
            case { Restoring: true } when lease.RestorationVisible(range.Requested, range.Enforced):
                Remove(gpu);

                Log("restored", $"Successfully restored original power to {Watts(lease.Original)}.", gpu);
                return;
            case { Restoring: false, Confirmed: false } when lease.ReductionVisible(range.Requested, range.Enforced):
                lease = lease with { Confirmed = true, PreviousApplied = range.Requested == lease.Applied ? null : lease.PreviousApplied };

                Save(lease);
                Log("reduced", $"Nvidia driver protection power limit ({Watts(lease.Applied)}) has been set.", gpu, LogLevel.Warning);
                break;
        }

        if (active.Length > 0)
        {
            foreach (var demand in active.Where(d =>
                         d.Mobile is not null && (d.Reaction.TargetMilliwatts < range.Minimum || d.Reaction.TargetMilliwatts > range.Maximum)))
            {
                demand.Mobile!.Result = new("failed", Message: "The saved mobile power limit is outside the current GPU range.");
            }

            var inRange = active.Where(d => d.Reaction.TargetMilliwatts >= range.Minimum && d.Reaction.TargetMilliwatts <= range.Maximum).ToArray();
            if (inRange.Length == 0)
            {
                if (active.Any(d => d.Mobile is null))
                {
                    throw new InvalidOperationException("Saved emergency limit is outside the current driver range.");
                }

                return;
            }

            active = inRange;
            var target = active.Min(d => d.Reaction.TargetMilliwatts);

            if (lease is null && range.Requested <= target)
            {
                if ((range.Enforced ?? range.Requested) <= target)
                {
                    SetMobileResult(active, new("applied", range.Enforced ?? range.Requested));
                }

                if (_alreadyBelow.Add(gpu))
                {
                    Log("already-limited", $"Current configured limit is {Watts(range.Requested)}, already at or below {Watts(target)}.", gpu);
                }

                return;
            }

            _alreadyBelow.Remove(gpu);

            var cap = Math.Min(lease?.Applied ?? range.Requested, target);
            var changing = lease is null || lease.Restoring || cap != lease.Applied;

            var next = new PowerLease(gpu, lease?.Original ?? range.Requested, cap,
                [.. (lease?.WarningIds ?? []).Concat(active.Select(d => d.Id)).Distinct().Order()],
                lease?.Manual == true || active.Any(d => !d.Reaction.AutoRestore),
                changing ? lease?.Applied : lease?.PreviousApplied,
                lease is null ? range.Enforced : lease.OriginalEnforced, !changing && lease!.Confirmed, HardwareId: identity);

            if (changing || lease!.Manual != next.Manual || !lease.WarningIds.SequenceEqual(next.WarningIds))
            {
                if (!StillCurrent(frame))
                {
                    return;
                }

                Save(next);

                if (changing)
                {
                    try
                    {
                        if (!StillCurrent(frame) || remote?.Token.IsCancellationRequested == true)
                        {
                            if (lease is null)
                            {
                                Remove(gpu);
                            }
                            else
                            {
                                Save(lease);
                            }

                            return;
                        }

                        Log("cap-requested", $"GPU protection triggered. Requesting Nvidia driver to set power limit to {Watts(cap)}.", gpu, LogLevel.Warning);

                        control.Change(range.Requested, cap);

                        foreach (var demand in active)
                        {
                            if (demand.Mobile is { } mobile)
                            {
                                mobile.MayHaveWritten = true;
                            }
                        }
                    }
                    catch
                    {
                        if (lease is null)
                        {
                            Remove(gpu);
                        }
                        else
                        {
                            Save(lease);
                        }

                        throw;
                    }
                }
            }

            if (!changing && next.Confirmed && (range.Enforced ?? range.Requested) <= cap)
            {
                SetMobileResult(active, new("applied", range.Enforced ?? range.Requested));
            }

            if (requestedRestore)
            {
                Log("held", "A warning is active. Keeping the GPU power limit.", gpu);
            }

            return;
        }

        var clear = demands.Where(d => d.Phase is null).Select(d => d.Id).ToHashSet();
        var blocking = demands.Any(d => d.Phase is not null && lease!.WarningIds.Contains(d.Id));

        if (blocking || (!requestedRestore && (lease!.Manual || lease.Restoring || !lease.WarningIds.All(clear.Contains))))
        {
            if (requestedRestore)
            {
                Log("held", "Warning recovery is incomplete. Keeping the GPU power limit.", gpu);
            }

            return;
        }

        if (!StillCurrent(frame))
        {
            if (requestedRestore && !restoreNow)
            {
                _restore[gpu] = 0;
            }

            return;
        }


        var restoring = lease! with { Restoring = true, RestoreNeedsEnforced = range.Requested == lease.Original };
        Save(restoring);

        var reason = requestedRestore && !lease.WarningIds.All(clear.Contains)
            ? "Manual GPU power restoration requested."
            : "GPU protection no longer required, warning condition cleared.";

        Log("restore-requested", $"{reason} Requesting Nvidia driver to restore power limit to {Watts(restoring.Original)}.", gpu);

        try
        {
            if (!StillCurrent(frame) || remote?.Token.IsCancellationRequested == true)
            {
                Save(lease);

                if (requestedRestore && !restoreNow)
                {
                    _restore[gpu] = 0;
                }

                return;
            }

            control.Change(range.Requested, restoring.Original);
        }
        catch
        {
            Save(lease);

            if (requestedRestore && !restoreNow)
            {
                _restore[gpu] = 0;
            }

            throw;
        }
    }

    private static void SetMobileResult(Demand[] demands, MobileWarningActionResult result)
    {
        foreach (var demand in demands)
        {
            if (demand.Mobile is { } mobile)
            {
                mobile.Result = result;
            }
        }
    }

    private bool StillCurrent(Frame frame)
    {
        var latest = _latest;

        return latest is not null && clock.GetElapsedTime(latest.Time) <= TimeSpan.FromSeconds(2)
                                  && _driverGeneration == discovery.DriverGeneration && ReferenceEquals(_inventory, hardware.Latest)
                                  && (frame.Demands.SequenceEqual(latest.Demands) || frame.Demands.ToHashSet().SetEquals(latest.Demands));
    }

    private void Save(PowerLease lease)
    {
        Write(_leases.Values.Where(l => l.GpuId != lease.GpuId).Append(lease));

        _leases[lease.GpuId] = lease;
        PublishHeld();
    }

    private void Remove(string gpu)
    {
        Write(_leases.Values.Where(l => l.GpuId != gpu));

        _leases.Remove(gpu);
        _restore.TryRemove(gpu, out _);

        PublishHeld();
    }

    private void Write(IEnumerable<PowerLease> leases)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        SettingsProfileStore.WriteAtomically(_path,
            JsonSerializer.Serialize(new PowerJournal(_boot, [.. leases]), AppJsonContext.Default.PowerJournal));
    }

    private void CloseSession(string gpu)
    {
        if (_sessions.Remove(gpu, out var session))
        {
            session.Dispose();
        }
    }

    private void PublishHeld() => _held = [.. _leases.Values.Select(l => new HeldGpuLimit(l.GpuId, l.Original, l.Applied, l.Restoring))];

    private static string Watts(uint value) => $"{value / 1000m:0.###} W";

    private void Log(string action, string message, string gpu, LogLevel level = LogLevel.Information) =>
        logger.LogActivity(level, "power." + action, "GPU protection", message, gpu);
}