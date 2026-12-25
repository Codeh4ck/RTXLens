using System.Diagnostics;
using Microsoft.Extensions.Logging;
using RTXLens.Contracts.Diagnostics;
using Microsoft.Extensions.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Configuration;
using RTXLens.Core.Diagnostics;
using RTXLens.Core.Utilities;

namespace RTXLens.Core.Plugins;

internal sealed class PluginWorker
{
    private readonly ISensorPluginFactory _factory;
    private readonly SensorStateStore _store;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _pluginAccessSemaphoreSlim = new(1);
    private readonly AsyncSignal _pollAsyncSignal = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _cancellationLock = new();
    private CancellationTokenSource? _pollCancellation;
    private PluginSettings _settings = new() { Enabled = false };
    private volatile bool _settingsApplied;
    private ISensorPlugin? _plugin;
    private Task _loop = Task.CompletedTask;
    private PluginState? _lastPollState;
    private DateTimeOffset _firstPollFailure;
    private int _pollFailures;
    private int _consecutiveOverruns;
    private long? _lastOverrunLog;
    private bool _reportedPersistentFailure;

    public PluginWorker(ISensorPluginFactory factory, SensorStateStore store, TimeProvider clock, ILogger logger)
    {
        _factory = factory;
        _store = store;
        _clock = clock;
        _logger = logger;

        _store.Register(Describe(_settings));
    }

    public void Start(PluginSettings settings)
    {
        _settings = settings;
        _settingsApplied = true;

        _store.Register(Describe(settings));
        _store.SetLifecycle(_factory.Id, settings.Enabled ? PluginState.Starting : PluginState.Disabled);

        LogEnabled(settings.Enabled);

        _loop = Task.Run(RunAsync);
    }

    private void LogEnabled(bool enabled)
    {
        var status = enabled ? "enabled" : "disabled";
        _logger.LogActivity(LogLevel.Information, $"plugin.{status}", _factory.Name, $"Plugin {status}.");
    }

    private ISensorPlugin CreateConfiguredPlugin(PluginSettings settings)
    {
        var plugin = _factory.Create(settings);
        try
        {
            plugin.ApplySettings(settings);
            return plugin;
        }
        catch
        {
            plugin.Dispose();
            throw;
        }
    }

    public PluginSettings CreateDefaultSettings(IConfigurationSection? bootstrap = null)
    {
        var defaults = _factory.CreateDefaultSettings();
        if (bootstrap is null)
        {
            return defaults;
        }

        var options = bootstrap.GetSection("Options");

        return new PluginSettings
        {
            Enabled = bootstrap.GetValue("Enabled", defaults.Enabled),
            PollIntervalMs = bootstrap.GetValue("PollIntervalMs", defaults.PollIntervalMs),
            StaleAfterMs = bootstrap.GetValue("StaleAfterMs", defaults.StaleAfterMs),
            Options = options.Exists() ? _factory.ReadBootstrapOptions(options) : defaults.Options
        };
    }

    public void ValidateSettings(PluginSettings settings) => _factory.ValidateSettings(settings);

    public async Task ApplyAsync(PluginSettings settings, CancellationToken cancellationToken)
    {
        if (_settingsApplied && settings.HasSameValues(Volatile.Read(ref _settings)))
        {
            return;
        }

        if (!settings.Enabled)
        {
            CancelCurrentPoll();
        }

        await _pluginAccessSemaphoreSlim.WaitAsync(cancellationToken);

        try
        {
            if (_settingsApplied && settings.HasSameValues(_settings))
            {
                return;
            }

            var enabledChanged = !_settingsApplied || _settings.Enabled != settings.Enabled;
            _settingsApplied = false;
            _store.Register(Describe(settings));

            if (!settings.Enabled)
            {
                _store.SetLifecycle(_factory.Id, PluginState.Stopping);
                _plugin?.Dispose();

                _plugin = null;

                _store.SetLifecycle(_factory.Id, PluginState.Disabled);
                ResetPollState();
            }
            else if (_plugin is null)
            {
                _store.SetLifecycle(_factory.Id, PluginState.Starting);
                _plugin = CreateConfiguredPlugin(settings);
            }
            else
            {
                _plugin.ApplySettings(settings);
            }

            _settings = settings;
            _settingsApplied = true;

            if (enabledChanged)
            {
                LogEnabled(settings.Enabled);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogActivity(LogLevel.Error, "plugin.configuration-failed", _factory.Name,
                "The plugin could not apply its settings.", eventViewer: true, exception: exception);

            throw;
        }
        finally
        {
            _pluginAccessSemaphoreSlim.Release();
            _pollAsyncSignal.Set();
        }
    }

    public async Task<T> ExecuteAsync<T>(Func<ISensorPlugin, T> action, CancellationToken cancellationToken)
    {
        await _pluginAccessSemaphoreSlim.WaitAsync(cancellationToken);
        try
        {
            return !_settings.Enabled
                ? throw new PluginUnavailableException($"Plugin '{_factory.Id}' is disabled.")
                : action(_plugin ??= CreateConfiguredPlugin(_settings));
        }
        finally
        {
            _pluginAccessSemaphoreSlim.Release();
        }
    }

    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        CancelCurrentPoll();

        await _pluginAccessSemaphoreSlim.WaitAsync(cancellationToken);

        try
        {
            if (!_settings.Enabled)
            {
                throw new PluginUnavailableException($"Plugin '{_factory.Id}' is disabled.");
            }

            _store.SetLifecycle(_factory.Id, PluginState.Stopping);
            _settingsApplied = false;

            _plugin?.Dispose();
            _plugin = null;

            _store.SetLifecycle(_factory.Id, PluginState.Starting);

            _plugin = CreateConfiguredPlugin(_settings);
            _settingsApplied = true;

            ResetPollState();

            _logger.LogActivity(LogLevel.Information, "plugin.restarted", _factory.Name, "Plugin restarted.");
        }
        catch (Exception exception) when (exception is not PluginUnavailableException)
        {
            _store.ReportError(_factory.Id, "Plugin restart failed; see service logs.");

            _logger.LogActivity(LogLevel.Error, "plugin.restart-failed", _factory.Name, "The plugin could not restart.",
                eventViewer: true, exception: exception);

            throw;
        }
        finally
        {
            _pluginAccessSemaphoreSlim.Release();
            _pollAsyncSignal.Set();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();

        _pollAsyncSignal.Set();

        await _loop.WaitAsync(cancellationToken);

        _stop.Dispose();
        _pluginAccessSemaphoreSlim.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await PollAsync();

                var interval = _settings.Enabled ? _settings.PollIntervalMs : 30000;
                await _pollAsyncSignal.WaitAsync(interval, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        finally
        {
            await _pluginAccessSemaphoreSlim.WaitAsync();
            try
            {
                _plugin?.Dispose();
                _plugin = null;
            }
            finally
            {
                _pluginAccessSemaphoreSlim.Release();
            }
        }
    }

    private async Task PollAsync()
    {
        await _pluginAccessSemaphoreSlim.WaitAsync(_stop.Token);

        try
        {
            if (!_settings.Enabled)
            {
                return;
            }

            using var poll = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);

            using (_cancellationLock.EnterScope())
            {
                _pollCancellation = poll;
            }

            var started = Stopwatch.GetTimestamp();
            try
            {
                _plugin ??= CreateConfiguredPlugin(_settings);

                var sample = await _plugin.PollAsync(poll.Token);
                poll.Token.ThrowIfCancellationRequested();

                _store.Update(_factory.Id, sample, _clock.GetUtcNow());

                LogPollResult(sample.State);
            }
            catch (OperationCanceledException) when (poll.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _store.ReportError(_factory.Id, "Polling failed; see service logs.");
                LogPollFailure(exception);
            }
            finally
            {
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var tag = new KeyValuePair<string, object?>("plugin", _factory.Id);

                TelemetryMetrics.PollDuration.Record(elapsed, tag);

                if (elapsed > _settings.PollIntervalMs)
                {
                    TelemetryMetrics.PollOverruns.Add(1, tag);

                    if (_plugin is IPollTimingSource timing && ++_consecutiveOverruns >= 2
                                                            && (_lastOverrunLog is not { } last || Stopwatch.GetElapsedTime(last) >= TimeSpan.FromMinutes(1)))
                    {
                        _logger.LogActivity(LogLevel.Warning, "plugin.poll-overrun", _factory.Name,
                            $"Repeated slow polls. Last poll took {elapsed:F1} ms (configured interval {_settings.PollIntervalMs} ms).",
                            timing.DescribeLastPoll());

                        _lastOverrunLog = Stopwatch.GetTimestamp();
                    }
                }
                else
                {
                    _consecutiveOverruns = 0;
                }
                using (_cancellationLock.EnterScope())
                {
                    _pollCancellation = null;
                }
            }
        }
        finally
        {
            _pluginAccessSemaphoreSlim.Release();
        }
    }

    private void LogPollResult(PluginState state)
    {
        switch (state)
        {
            case PluginState.Ready when (_lastPollState != state || _pollFailures > 0):
                {
                    if (_lastPollState is null && _pollFailures == 0)
                    {
                        _logger.LogActivity(LogLevel.Information, "plugin.device-ready", _factory.Name, "Device detected. Readings are available.");
                    }
                    else
                    {
                        var detail = _pollFailures > 0 ? $"Failed polls before recovery: {_pollFailures}." : null;
                        _logger.LogActivity(LogLevel.Information, "plugin.recovered", _factory.Name, "Device readings recovered.", detail);
                    }

                    break;
                }
            case PluginState.NoDevice when _lastPollState != state:
                {
                    if (_lastPollState == PluginState.Ready)
                    {
                        _logger.LogActivity(LogLevel.Warning, "plugin.device-lost", _factory.Name, "A previously reporting device is unavailable.");
                    }
                    else if (_pollFailures == 0)
                    {
                        _logger.LogActivity(LogLevel.Information, "plugin.no-device", _factory.Name, "No matching device detected.");
                    }

                    break;
                }
        }

        _lastPollState = state;
        _pollFailures = 0;
        _reportedPersistentFailure = false;
    }

    private void LogPollFailure(Exception exception)
    {
        var now = _clock.GetUtcNow();

        if (++_pollFailures == 1)
        {
            _firstPollFailure = now;

            _logger.LogActivity(LogLevel.Warning, "plugin.poll-failed", _factory.Name,
                exception is TimeoutException ? "Device response timed out. Retrying." : "Could not read the device. Retrying.",
                exception.GetType().Name);
        }
        else if (!_reportedPersistentFailure && now - _firstPollFailure >= TimeSpan.FromSeconds(15))
        {
            _reportedPersistentFailure = true;

            _logger.LogActivity(LogLevel.Error, "plugin.poll-persistent-failure", _factory.Name,
                "Device readings are still unavailable after retries.",
                $"Failed polls so far: {_pollFailures}.", eventViewer: true, exception: exception);
        }
    }

    private void ResetPollState()
    {
        _consecutiveOverruns = 0;
        _lastOverrunLog = null;
        _lastPollState = null;
        _pollFailures = 0;
        _reportedPersistentFailure = false;
    }

    private void CancelCurrentPoll()
    {
        using (_cancellationLock.EnterScope())
        {
            _pollCancellation?.Cancel();
        }
    }

    private PluginDescriptor Describe(PluginSettings settings) => new(_factory.Id, _factory.Name,
        TimeSpan.FromMilliseconds(settings.PollIntervalMs), TimeSpan.FromMilliseconds(settings.StaleAfterMs));
}
