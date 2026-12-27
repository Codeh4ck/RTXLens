using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Warnings;
using RTXLens.Core.Diagnostics;
using RTXLens.Service.Configuration;

using RTXLens.Warnings;

namespace RTXLens.Service.Services;

internal enum ShutdownOutcome { Accepted, Rejected, Unconfirmed, RetryableFailure }

internal interface IWarningShutdown
{
    ShutdownOutcome Request();
}

internal sealed class WindowsWarningShutdown : IWarningShutdown
{
    public ShutdownOutcome Request()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };

        foreach (var argument in new[] { "/s", "/t", "0", "/d", "p:0:0", "/c", "RTX Lens protection warning" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows shutdown command.");

        try
        {
            if (!process.WaitForExit(5000))
            {
                return ShutdownOutcome.Unconfirmed;
            }

            return process.ExitCode == 0 ? ShutdownOutcome.Accepted : ShutdownOutcome.Rejected;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            return ShutdownOutcome.Unconfirmed;
        }
    }
}

internal sealed class WarningShutdownCoordinator(
    ILogger<WarningShutdownCoordinator> logger,
    RuntimeConfigurationFile configurationFile,
    TimeProvider clock,
    IWarningShutdown shutdown)
{
    private readonly Lock _shutdownLock = new();
    private readonly Dictionary<string, Countdown> _countdowns = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _boot = clock.GetUtcNow() - TimeSpan.FromMilliseconds(Environment.TickCount64);

    private volatile bool _requested;

    public DateTimeOffset? ShutdownAt { get; private set; }

    private bool _rejected;
    private DateTimeOffset _retryAfter;
    private int _retryDelaySeconds;

    private string ReasonPath => Path.Combine(Path.GetDirectoryName(configurationFile.Path)!, "last-warning-shutdown.json");

    public void Evaluate(IReadOnlyList<WarningShutdownCandidate> candidates)
    {
        if (_requested)
        {
            return;
        }

        if (candidates.Count == 0)
        {
            _rejected = false;
            _retryAfter = default;
            _retryDelaySeconds = 0;
        }

        var remaining = new HashSet<string>(StringComparer.Ordinal);
        WarningShutdownCandidate? due = null;
        var earliest = DateTimeOffset.MaxValue;

        foreach (var warning in candidates)
        {
            remaining.Add(warning.Key);

            if (!_countdowns.ContainsKey(warning.Key))
            {
                logger.LogActivity(LogLevel.Warning, "protection.shutdown-countdown", warning.Source,
                    $"Shutdown countdown started for {warning.Definition.Title}.",
                    $"Delay: {warning.Profile.ShutdownAfterSeconds} seconds.");
            }

            if (!_countdowns.TryGetValue(warning.Key, out var timer) || timer.Profile != warning.Profile
                                                                     || timer.Limits != warning.Limits || warning.ObservedAt < timer.Last
                                                                     || warning.ObservedAt - timer.Last > warning.MaxAge)
            {
                timer = new(warning.Profile, warning.Limits, warning.ObservedAt, warning.ObservedAt, warning.Source);
            }

            timer = timer with { Last = warning.ObservedAt };
            _countdowns[warning.Key] = timer;

            var deadline = timer.Start.AddSeconds(warning.Profile.ShutdownAfterSeconds!.Value);

            if (!_rejected && warning.ObservedAt >= _retryAfter
                           && warning.ObservedAt >= deadline
                           && (deadline < earliest || (deadline == earliest && string.CompareOrdinal(warning.Key, due?.Key) < 0)))
            {
                earliest = deadline;
                due = warning;
            }
        }

        foreach (var key in _countdowns.Keys.Where(key => !remaining.Contains(key)).ToArray())
        {
            var countdown = _countdowns[key];
            _countdowns.Remove(key);

            logger.LogActivity(LogLevel.Information, "protection.shutdown-cancelled", countdown.Source,
                "Shutdown countdown ended because the warning is no longer confirmed.");
        }

        ShutdownAt = _countdowns.Count == 0 ? null : _countdowns.Values.Min(timer => timer.Start.AddSeconds(timer.Profile.ShutdownAfterSeconds!.Value));
        
        if (due is null)
        {
            return;
        }

        var outcome = Request(due, candidates);

        switch (outcome)
        {
            case ShutdownOutcome.Rejected:
                _rejected = true;
                break;
            case ShutdownOutcome.RetryableFailure:
                _retryDelaySeconds = _retryDelaySeconds == 0 ? 5 : Math.Min(60, _retryDelaySeconds * 2);
                _retryAfter = due.ObservedAt.AddSeconds(_retryDelaySeconds);
                break;
        }
    }

    public WarningShutdownReason? ReadAfterBoot()
    {
        using (_shutdownLock.EnterScope())
        {
            var reason = Read();
            return reason is not null && _boot > reason.BootTime.AddSeconds(5) ? reason : null;
        }
    }

    public void Acknowledge(string id)
    {
        using (_shutdownLock.EnterScope())
        {
            if (ReadAfterBoot()?.Id == id)
            {
                File.Delete(ReasonPath);
            }
        }
    }

    private WarningShutdownReason? Read()
    {
        try
        {
            return File.Exists(ReasonPath) ? JsonSerializer.Deserialize(File.ReadAllText(ReasonPath), AppJsonContext.Default.WarningShutdownReason) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "Could not read the last warning shutdown reason");
            return null;
        }
    }

    private ShutdownOutcome Request(WarningShutdownCandidate warning, IReadOnlyList<WarningShutdownCandidate> candidates)
    {
        var others = candidates
            .Where(item => item.Observation.Id != warning.Observation.Id)
            .DistinctBy(item => item.Observation.Id)
            .Select(item => $"{item.Observation.DeviceId} · {item.Definition.Title} · {item.Profile.Name}");

        var detail = string.Join(Environment.NewLine, others.Prepend($"{warning.Observation.DeviceId} · {warning.Observation.Detail}"));

        var reason = new WarningShutdownReason(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), _boot,
            warning.Source, warning.Profile.Name, warning.Definition.Title, detail);

        return Request(reason, () => true)!.Value;
    }

    public ShutdownOutcome? RequestMobile(WarningState warning, Func<bool> isCurrent) =>
        Request(new WarningShutdownReason(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), _boot, warning.PluginId,
            "Mobile warning action", warning.Title, $"{warning.DeviceId} · {warning.Detail}"), isCurrent);

    private ShutdownOutcome? Request(WarningShutdownReason reason, Func<bool> isCurrent)
    {
        using (_shutdownLock.EnterScope())
        {
            if (!isCurrent())
            {
                return null;
            }

            if (_requested)
            {
                return ShutdownOutcome.Accepted;
            }

            var recorded = false;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ReasonPath)!);
                SettingsProfileStore.WriteAtomically(ReasonPath, JsonSerializer.Serialize(reason, AppJsonContext.Default.WarningShutdownReason));

                recorded = true;

                logger.LogActivity(LogLevel.Warning, "protection.shutdown-requested", reason.Source,
                    $"Requesting Windows shutdown for {reason.Warning}.", reason.ProfileName, eventViewer: true);

                var outcome = shutdown.Request();
                _requested = outcome is ShutdownOutcome.Accepted or ShutdownOutcome.Unconfirmed;

                switch (outcome)
                {
                    case ShutdownOutcome.Unconfirmed:
                        logger.LogActivity(LogLevel.Error, "protection.shutdown-unconfirmed", reason.Source,
                            "Windows did not confirm the shutdown outcome. Further requests are suspended.", reason.Warning, eventViewer: true);
                        break;
                    case ShutdownOutcome.Rejected:
                        logger.LogActivity(LogLevel.Error, "protection.shutdown-rejected", reason.Source,
                            "Windows rejected the shutdown command.", reason.Warning, eventViewer: true);
                        RemoveFailedReason();
                        break;
                }

                return outcome;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                logger.LogActivity(LogLevel.Error, "protection.shutdown-failed", reason.Source,
                    "The service could not request Windows shutdown.", reason.Warning, eventViewer: true, exception: error);

                if (recorded)
                {
                    RemoveFailedReason();
                }

                return ShutdownOutcome.RetryableFailure;
            }
        }
    }

    private void RemoveFailedReason()
    {
        try
        {
            File.Delete(ReasonPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not remove the failed warning shutdown reason");
        }
    }

    private sealed record Countdown(DeviceWarningProfile Profile, ConnectorWarningLimits Limits, DateTimeOffset Start, DateTimeOffset Last, string Source);
}
