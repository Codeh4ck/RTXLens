using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace RTXLens.Service.Services;

internal sealed class ForegroundFrameRate(string traceSession, TimeProvider time, ILogger<ForegroundFrameRate> logger) : BackgroundService
{
    private static readonly TimeSpan ForegroundLifetime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(4);
    private readonly Lock _sync = new();
    private readonly Dictionary<int, Focus> _focus = [];
    private int _session;
    private DateTimeOffset _lastRequest;
    private DateTimeOffset _lastDesktopRequest;
    private double? _fps;
    private DateTimeOffset _sampleAt;

    internal readonly record struct Reading(double Value, bool IsDisplayRefreshRate);

    private readonly record struct Focus(int ProcessId, int? DisplayHz, DateTimeOffset ReportedAt);
    private readonly record struct Target(int Session, int ProcessId);

    public void Report(int session, int processId, int? displayHz = null)
    {
        lock (_sync)
        {
            var now = time.GetUtcNow();
            if (_session == session && (!_focus.TryGetValue(session, out var old) || old.ProcessId != processId))
            {
                _fps = null;
            }

            _focus[session] = new Focus(processId, displayHz is > 1 ? displayHz : null, now);
        }
    }

    public Reading? Read(int session, bool includeDisplay = false)
    {
        lock (_sync)
        {
            _lastDesktopRequest = time.GetUtcNow();
            return ReadSession(session, includeDisplay, _lastDesktopRequest);
        }
    }

    public Reading? ReadForWidget(int? consoleSession = null)
    {
        var console = consoleSession ?? (OperatingSystem.IsWindows() ? unchecked((int)WTSGetActiveConsoleSessionId()) : 0);

        lock (_sync)
        {
            var now = time.GetUtcNow();
            if (now - _lastDesktopRequest < RequestLifetime && TryGetFreshFocus(_session, now, out _))
            {
                return ReadSession(_session, includeDisplay: true, now);
            }

            if (TryGetFreshFocus(console, now, out _))
            {
                return ReadSession(console, includeDisplay: true, now);
            }

            // A single signed-in remote session can supply the reading when the console has no Notifier.
            var sessions = _focus.Where(pair => now - pair.Value.ReportedAt < ForegroundLifetime).Take(2).ToArray();
            return sessions.Length == 1 ? ReadSession(sessions[0].Key, includeDisplay: true, now) : null;
        }
    }

    private Reading? ReadSession(int session, bool includeDisplay, DateTimeOffset now)
    {
        if (_session != session)
        {
            _session = session;
            _fps = null;
        }

        _lastRequest = now;
        if (GetTarget(now) is not null && now - _sampleAt < TimeSpan.FromSeconds(2) && _fps is { } fps)
        {
            return new Reading(fps, IsDisplayRefreshRate: false);
        }

        return includeDisplay && TryGetFreshFocus(session, now, out var focus) && focus.DisplayHz is { } hz
            ? new Reading(hz, IsDisplayRefreshRate: true)
            : null;
    }

    private bool TryGetFreshFocus(int session, DateTimeOffset now, out Focus focus) =>
        _focus.TryGetValue(session, out focus) && now - focus.ReportedAt < ForegroundLifetime;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(executable))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(350));
        CancellationTokenSource? captureStop = null;

        var capture = Task.CompletedTask;
        Target? active = null;
        var retryAt = DateTimeOffset.MinValue;

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Target? next;
                var now = time.GetUtcNow();

                lock (_sync)
                {
                    foreach (var session in _focus.Where(pair => now - pair.Value.ReportedAt > TimeSpan.FromSeconds(15)).Select(pair => pair.Key).ToArray())
                    {
                        _focus.Remove(session);
                    }

                    next = GetTarget(now);
                }

                if (next == active && (!capture.IsCompleted || now < retryAt))
                {
                    continue;
                }

                if (captureStop is not null)
                {
                    await captureStop.CancelAsync();
                    await capture;

                    captureStop.Dispose();
                    captureStop = null;
                }

                active = next;
                retryAt = now.AddSeconds(5);

                if (next is { } target && IsCaptureTarget(target))
                {
                    captureStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    capture = CaptureAsync(executable, target, captureStop.Token);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            if (captureStop is not null)
            {
                await captureStop.CancelAsync();
                await capture;

                captureStop.Dispose();
            }
        }
    }

    private Target? GetTarget(DateTimeOffset now) =>
        now - _lastRequest < RequestLifetime && TryGetFreshFocus(_session, now, out var focus) &&
        focus.ProcessId > 0
            ? new(_session, focus.ProcessId)
            : null;

    private static bool IsCaptureTarget(Target target)
    {
        try
        {
            using var process = Process.GetProcessById(target.ProcessId);
            return process.SessionId == target.Session && process.ProcessName is not ("explorer" or "dwm" or "RTXLens.App" or "RTXLens.Notifier");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private async Task CaptureAsync(string executable, Target target, CancellationToken token)
    {
        var startInfo = CreateStartInfo(executable);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        var family = new ForegroundProcessFamily(target.ProcessId, time);
        if (family.ExecutableName is { } name)
        {
            startInfo.ArgumentList.Add("--process_name");
            startInfo.ArgumentList.Add(name);
        }
        else
        {
            startInfo.ArgumentList.Add("--process_id");
            startInfo.ArgumentList.Add(target.ProcessId.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var argument in new[]
        {
            "--session_name", traceSession,
            "--stop_existing_session", "--terminate_on_proc_exit", "--output_stdout", "--no_console_stats",
            "--no_track_input", "--no_track_gpu", "--exclude_dropped", "--v1_metrics"
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return;
            }

            var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);

            try
            {
                var samples = new PresentMonFrameSamples(time, target.ProcessId, family.Contains);
                while (await process.StandardOutput.ReadLineAsync(token) is { } line)
                {
                    if (samples.Accept(line) is { } fps)
                    {
                        lock (_sync)
                        {
                            var now = time.GetUtcNow();
                            if (GetTarget(now) == target)
                            {
                                _fps = fps;
                                _sampleAt = now;
                            }
                        }
                    }
                }

                await process.WaitForExitAsync(token);
                if (process.ExitCode != 0)
                {
                    logger.LogDebug("PresentMon exited with code {ExitCode}", process.ExitCode);
                }
            }
            finally
            {
                await StopCaptureAsync(executable, process);

                await drainErrors;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogDebug(error, "PresentMon capture is unavailable");
        }
    }

    private async Task StopCaptureAsync(string executable, Process capture)
    {
        if (capture.HasExited)
        {
            return;
        }

        try
        {
            var stopInfo = CreateStartInfo(executable);
            stopInfo.ArgumentList.Add("--session_name");
            stopInfo.ArgumentList.Add(traceSession);
            stopInfo.ArgumentList.Add("--terminate_existing_session");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var stop = Process.Start(stopInfo);

            try
            {
                if (stop is not null)
                {
                    await stop.WaitForExitAsync(timeout.Token);
                }
            }
            finally
            {
                if (stop is { HasExited: false })
                {
                    KillIfRunning(stop);
                }
            }
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            logger.LogDebug(error, "PresentMon did not confirm trace cleanup");
        }
        finally
        {
            KillIfRunning(capture);

            using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await capture.WaitForExitAsync(exit.Token);
        }
    }

    private static void KillIfRunning(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // The process has just exited.
        }
    }

    private static ProcessStartInfo CreateStartInfo(string executable) => new(executable)
    {
        WorkingDirectory = Path.GetDirectoryName(executable)!,
        CreateNoWindow = true,
        UseShellExecute = false
    };
}

internal sealed class PresentMonFrameSamples(TimeProvider time, int foregroundProcess, Func<int, bool>? belongsToForeground = null)
{
    private long _windowStart = time.GetTimestamp();
    private readonly Dictionary<(int ProcessId, string Chain), (int Frames, double Milliseconds)> _chains = [];
    private int _processFromEnd;
    private int _swapChainFromEnd;
    private int _durationFromEnd;

    public double? Accept(string line)
    {
        var fields = line.Split(',');
        if (fields[0] == "Application")
        {
            _processFromEnd = fields.Length - Array.IndexOf(fields, "ProcessID");
            _swapChainFromEnd = fields.Length - Array.IndexOf(fields, "SwapChainAddress");
            _durationFromEnd = fields.Length - Array.FindIndex(fields, field => field.Equals("MsBetweenDisplayChange", StringComparison.OrdinalIgnoreCase));

            _chains.Clear();
            _windowStart = time.GetTimestamp();

            return null;
        }

        if (_processFromEnd <= 0 || _processFromEnd > fields.Length ||
            _swapChainFromEnd <= 0 || _swapChainFromEnd > fields.Length ||
            !int.TryParse(fields[^_processFromEnd], NumberStyles.None, CultureInfo.InvariantCulture, out var processId) ||
            (processId != foregroundProcess && belongsToForeground?.Invoke(processId) != true) ||
            _durationFromEnd <= 0 || _durationFromEnd > fields.Length ||
            !double.TryParse(fields[^_durationFromEnd], NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ||
            !double.IsFinite(duration) || duration <= 0 || duration > 2000)
        {
            return null;
        }

        var chain = (processId, fields[^_swapChainFromEnd]);
        var sample = _chains.GetValueOrDefault(chain);

        _chains[chain] = (sample.Frames + 1, sample.Milliseconds + duration);

        if (time.GetElapsedTime(_windowStart) < TimeSpan.FromSeconds(1))
        {
            return null;
        }

        var best = _chains
            .Where(pair => pair.Value.Milliseconds >= 100)
            .MaxBy(pair => (pair.Value.Frames, pair.Key.ProcessId == foregroundProcess)).Value;

        _chains.Clear();
        _windowStart = time.GetTimestamp();

        return best.Frames > 0 ? 1000 * best.Frames / best.Milliseconds : null;
    }
}
