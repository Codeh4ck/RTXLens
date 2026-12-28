using System.Text.Json;
using RTXLens.Core.Configuration;
using RTXLens.Core.Diagnostics;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Monitoring;
using RTXLens.Core.Plugins;
using RTXLens.Core.Utilities;

namespace RTXLens.Service.Configuration;

public sealed class RuntimeConfigurationService(
    ILogger<RuntimeConfigurationService> logger,
    PluginRuntimeManager runtime,
    RuntimeConfigurationFile file,
    IConfiguration bootstrap) : BackgroundService, IRuntimeConfiguration
{
    private readonly SemaphoreSlim _configurationSemaphoreSlim = new(1);
    private readonly AsyncSignal _reloadAsyncSignal = new();
    private readonly string _epoch = Guid.NewGuid().ToString("N");

    private ConfigurationSnapshot _current = new(0, new ServiceConfiguration());
    private FileSystemWatcher? _watcher;
    private string? _observedContents;

    public ConfigurationSnapshot Current => Volatile.Read(ref _current);
    public event Action? Changed;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(file.Path))!;
        Directory.CreateDirectory(directory);

        ServiceConfiguration configuration;
        bool persistDefaults;

        var backup = file.Path + ".bak";

        if (File.Exists(file.Path) || File.Exists(backup))
        {
            try
            {
                _observedContents = await ReadContentsAsync(cancellationToken);
                configuration = LoadConfiguration(_observedContents, out persistDefaults);

                if (persistDefaults)
                {
                    SettingsProfileStore.WriteAtomically(file.Path + ".before-migration", _observedContents);
                }
            }
            catch (Exception error) when (File.Exists(backup) && error is FileNotFoundException or JsonException or ArgumentException or InvalidDataException)
            {
                configuration = LoadConfiguration(await File.ReadAllTextAsync(backup, cancellationToken), out _);
                if (_observedContents is not null)
                {
                    SettingsProfileStore.WriteAtomically(file.Path + ".invalid", _observedContents);
                }

                persistDefaults = true;

                logger.LogActivity(LogLevel.Warning, "configuration.recovered", "Configuration",
                    "Restoring the last valid service configuration from backup.", exception: error);
            }
        }
        else
        {
            configuration = runtime.CreateDefaults(bootstrap.GetSection("Plugins")) with
            {
                Monitoring = bootstrap.GetSection("Monitoring").Get<MonitoringOptions>() ?? new MonitoringOptions(),
                Warnings = RuntimeJson.ReadWarningOptions(bootstrap.GetSection("Warnings"))
            };

            configuration = PrepareStartup(RuntimeJson.Upgrade(configuration));
            persistDefaults = true;
        }

        if (persistDefaults)
        {
            _observedContents = RuntimeJson.Serialize(configuration);
            await PersistAsync(_observedContents, cancellationToken);
        }

        runtime.Start(configuration);
        SaveBackup(configuration);

        Volatile.Write(ref _current, new ConfigurationSnapshot(1, configuration, Version: CreateVersion(1)));

        _watcher = new FileSystemWatcher(directory, Path.GetFileName(file.Path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
        };

        _watcher.Changed += OnFileChanged;
        _watcher.Created += OnFileChanged;
        _watcher.Deleted += OnFileChanged;
        _watcher.Renamed += OnFileChanged;
        _watcher.Error += (_, _) => _reloadAsyncSignal.Set();

        _watcher.EnableRaisingEvents = true;

        logger.LogActivity(LogLevel.Information, "configuration.loaded", "Configuration",
            persistDefaults ? "Service configuration loaded and defaults or migrations saved." : "Service configuration loaded.");

        await base.StartAsync(cancellationToken);
    }

    private ServiceConfiguration LoadConfiguration(string contents, out bool migrated)
    {
        var original = RuntimeJson.Deserialize(contents);
        var before = RuntimeJson.Serialize(original);
        var configuration = runtime.MigrateConfiguration(RuntimeJson.Upgrade(original));

        foreach (var (id, settings) in runtime.CreateDefaults().Plugins)
        {
            configuration.Plugins.TryAdd(id, settings);
        }

        configuration = PrepareStartup(configuration);
        migrated = before != RuntimeJson.Serialize(configuration);

        return configuration;
    }

    private ServiceConfiguration PrepareStartup(ServiceConfiguration configuration)
    {
        configuration = runtime.WarningRegistry.Migrate(configuration);

        if (configuration.Monitoring.ConnectorProfiles.Version == 0)
        {
            configuration.Monitoring.Selections.Clear();
            configuration.Monitoring.ConnectorProfiles = runtime.ConnectorProfiles.CreateDefaults();
        }

        configuration = Fleet.PolicyConfiguration.Protect(configuration, configuration, true);
        runtime.Validate(configuration);

        return configuration;
    }

    private void SaveBackup(ServiceConfiguration configuration)
    {
        try
        {
            SettingsProfileStore.WriteAtomically(file.Path + ".bak", RuntimeJson.Serialize(configuration));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogActivity(LogLevel.Warning, "configuration.backup-failed", "Configuration",
                "Could not back up the active service configuration.", exception: error);
        }
    }

    public Task<ConfigurationSnapshot> UpdateAsync(Func<ServiceConfiguration, ServiceConfiguration> update,
        CancellationToken cancellationToken, string? expectedVersion = null) =>
        UpdateCoreAsync(update, cancellationToken, expectedVersion, false);

    internal Task<ConfigurationSnapshot> UpdateDeploymentAsync(Func<ServiceConfiguration, ServiceConfiguration> update,
        CancellationToken token, string? expectedVersion) => UpdateCoreAsync(update, token, expectedVersion, true);

    private async Task<ConfigurationSnapshot> UpdateCoreAsync(Func<ServiceConfiguration, ServiceConfiguration> update,
        CancellationToken cancellationToken, string? expectedVersion, bool deployment)
    {
        await _configurationSemaphoreSlim.WaitAsync(cancellationToken);

        try
        {
            var previous = Current;
            if (expectedVersion is not null && expectedVersion != previous.Version)
            {
                throw new ConfigurationConflictException();
            }

            var updated = RuntimeJson.Clone(update(RuntimeJson.Clone(previous.Configuration)));
            if (updated.SchemaVersion == 0)
            {
                updated = updated with { FleetManagement = previous.Configuration.FleetManagement };
            }

            var candidate = runtime.WarningRegistry.Migrate(RuntimeJson.Upgrade(updated));

            if (!deployment)
            {
                candidate = Fleet.PolicyConfiguration.Protect(previous.Configuration, candidate, false);
            }

            await CommitAsync(candidate, null, cancellationToken);
            return Current;
        }
        catch (ArgumentException)
        {
            logger.LogActivity(LogLevel.Warning, "configuration.apply-rejected", "Configuration", "The service rejected invalid settings.");
            throw;
        }
        finally
        {
            _configurationSemaphoreSlim.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _reloadAsyncSignal.WaitAsync(1000, stoppingToken);
                await ReloadAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _configurationSemaphoreSlim.WaitAsync(cancellationToken);

        var previous = Current;
        string? contents = null;

        try
        {
            contents = await ReadContentsAsync(cancellationToken);

            if (contents == _observedContents)
            {
                return;
            }

            _observedContents = contents;

            var original = RuntimeJson.Deserialize(contents);
            var candidate = runtime.WarningRegistry.Migrate(runtime.MigrateConfiguration(RuntimeJson.Upgrade(original)));

            candidate = Fleet.PolicyConfiguration.Protect(previous.Configuration, candidate, true);

            await CommitAsync(candidate, contents, cancellationToken, original.SchemaVersion != candidate.SchemaVersion
                                                                      || (previous.Configuration.InstalledPolicy is not null &&
                                                                          RuntimeJson.Serialize(candidate) != contents));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (contents is null)
            {
                _observedContents = null;
            }
            if (ReferenceEquals(Current, previous) && Current.LastError != exception.Message)
            {
                logger.LogActivity(LogLevel.Warning, "configuration.reload-rejected", "Configuration",
                    "Settings from disk were rejected. The service retained the last valid configuration.",
                    eventViewer: true, exception: exception);

                Publish(Current with { LastError = exception.Message });
            }
        }
        finally
        {
            _configurationSemaphoreSlim.Release();
        }
    }

    private async Task CommitAsync(ServiceConfiguration candidate, string? fileContents, CancellationToken cancellationToken, bool migrate = false)
    {
        var previous = Current;
        if (candidate.Monitoring.ConnectorProfiles.Version == 0)
        {
            candidate.Monitoring.ConnectorProfiles = RuntimeJson.Clone(previous.Configuration).Monitoring.ConnectorProfiles;
        }

        runtime.Validate(candidate);

        if (migrate)
        {
            SettingsProfileStore.WriteAtomically(file.Path + ".before-migration", fileContents!);
        }

        var contents = fileContents;
        if (contents is null || migrate)
        {
            contents = RuntimeJson.Serialize(candidate);
            await SaveUpdateAsync(contents, cancellationToken);
        }

        var fromDisk = fileContents is not null;

        // After persisting an API update, finish applying even if the caller disconnects.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(fromDisk ? cancellationToken : CancellationToken.None);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        var revision = previous.Revision + 1;
        try
        {
            await runtime.ApplyAsync(candidate, deadline.Token);
        }
        catch (Exception applyError)
        {
            _observedContents = contents;

            var failure = await RecoverAsync(applyError, revision, async () =>
            {
                var restored = RuntimeJson.Serialize(previous.Configuration);
                await PersistAsync(restored, CancellationToken.None);

                _observedContents = restored;
            }, async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await runtime.ApplyAsync(previous.Configuration, timeout.Token);
            });

            var detail = failure?.Message ?? $"Applying revision {revision} failed: {applyError.Message}. Disk and runtime were restored to revision {previous.Revision}.";

            logger.LogActivity(failure is null ? LogLevel.Warning : LogLevel.Error, failure is null ? "configuration.rolled-back" : "configuration.rollback-failed",
                "Configuration", detail, eventViewer: true, exception: (Exception?)failure ?? applyError);

            Publish(previous with { LastError = detail });

            if (failure is not null)
            {
                throw failure;
            }

            throw;
        }

        _observedContents = contents;

        SaveBackup(candidate);
        Publish(new ConfigurationSnapshot(revision, candidate, Version: CreateVersion(revision)));

        logger.LogActivity(LogLevel.Information, fromDisk ? "configuration.reloaded" : "configuration.applied",
            "Configuration", fromDisk ? "Service settings reloaded from disk." : "Service settings applied.", $"Revision {revision}.");
    }

    internal static async Task<AggregateException?> RecoverAsync(Exception applyError, long revision, Func<Task> restoreFile, Func<Task> restoreRuntime)
    {
        List<Exception> errors = [applyError];

        var disk = await Restore("Disk", restoreFile);
        var hardware = await Restore("Runtime", restoreRuntime);

        return errors.Count == 1 ? null : new AggregateException($"Applying revision {revision} failed: {applyError.Message}. {disk}. {hardware}.", errors);

        async Task<string> Restore(string target, Func<Task> operation)
        {
            try
            {
                await operation();
                return $"{target} restored";
            }
            catch (Exception error)
            {
                errors.Add(error);
                return $"{target} restore failed: {error.Message}";
            }
        }
    }

    private void Publish(ConfigurationSnapshot snapshot)
    {
        Volatile.Write(ref _current, snapshot);

        if (Changed is not { } handlers)
        {
            return;
        }

        foreach (var invocationItem in handlers.GetInvocationList())
        {
            var notify = (Action)invocationItem;

            try
            {
                notify();
            }
            catch (Exception error)
            {
                logger.LogActivity(LogLevel.Error, "configuration.notification-failed", "Configuration",
                    $"A listener failed after revision {snapshot.Revision} was published.", exception: error);
            }
        }
    }

    private async Task SaveUpdateAsync(string contents, CancellationToken cancellationToken)
    {
        try
        {
            await PersistAsync(contents, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            var detail = $"Could not save revision {Current.Revision + 1}: {error.Message}";

            logger.LogActivity(LogLevel.Error, "configuration.save-failed", "Configuration",
                "The service could not save its settings.", detail, eventViewer: true, exception: error);

            Publish(Current with { LastError = detail });

            throw;
        }
    }

    private async Task PersistAsync(string contents, CancellationToken cancellationToken)
    {
        var temporaryPath = file.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await File.WriteAllTextAsync(temporaryPath, contents, cancellationToken);
            await ReplaceFileAsync(temporaryPath, cancellationToken);
        }
        catch
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(cleanup, "Could not remove a temporary configuration file");
            }

            throw;
        }
    }

    private async Task ReplaceFileAsync(string temporaryPath, CancellationToken cancellationToken)
    {
        // A Windows reader can briefly block renaming the destination. Retry only the atomic move.
        for (var delayMs = 20; ; delayMs *= 2)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                File.Move(temporaryPath, file.Path, overwrite: true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows()
                                          && delayMs <= 160
                                          && (error is UnauthorizedAccessException || (error is IOException && (error.HResult & 0xffff) is 32 or 33)))
            {
                await Task.Delay(delayMs, cancellationToken);
            }
        }
    }

    private async Task<string> ReadContentsAsync(CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);

        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs args) => _reloadAsyncSignal.Set();
    private string CreateVersion(long revision) => $"{_epoch}:{revision}";

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken);
        }
        finally
        {
            await runtime.StopAsync(cancellationToken);
        }
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        base.Dispose();
        _configurationSemaphoreSlim.Dispose();
    }
}
