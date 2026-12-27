using RTXLens.Plugins.Msi.Contracts;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RTXLens.Contracts.Monitoring;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RTXLens.App.ViewModels.Appearance;
using RTXLens.Client.Http;
using RTXLens.Client.Streaming;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Presentation.Configuration;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;

namespace RTXLens.App.ViewModels.Shell;

internal sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _displayTimer;
    private readonly DispatcherTimer _frameRateTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly PreferencesStore _store;
    private readonly Func<Uri, HttpClient> _createHttpClient;
    private readonly int _desktopSession = GetDesktopSession();
    private readonly Lock _recordingModeLock = new();

    private HttpClient _http = null!;
    private MonitoringApiClient _liveApi = null!;
    private PluginCatalog? _liveCatalog;
    private ConfigurationSnapshot? _liveConfiguration;
    private string _liveConnection = "Connecting to monitoring service…";
    private MonitoringSession _session = null!;
    private CancellationTokenSource? _connectionStop;
    private Task _connectionTask = Task.CompletedTask;
    private bool _readingFrameRate;
    private Task _pacingRequest = Task.CompletedTask;
    private Guid? _framePacingCapture;
    private Guid? _framePacingInstance;
    private long _framePacingSequence;
    private bool _frameRateVisible = true;
    private DateTimeOffset _nextFreshnessCheck;
    private bool _connected;
    private bool _started;
    private bool _disposed;

    internal bool FleetManagerEnabled => _liveConfiguration?.Configuration.FleetManagement is { Enabled: true, ManagerEnabled: true };

    internal Task<Contracts.Fleet.WorkstationResult> SendWorkstationCommandAsync(Guid link, Contracts.Fleet.WorkstationCommand command, CancellationToken token) =>
        _liveApi.SendWorkstationCommandAsync(link, command, token);

    internal Task<Contracts.Fleet.FleetDashboard> GetFleetDashboardAsync(Guid? details, CancellationToken token, string? gpuId = null) =>
        _liveApi.GetFleetDashboardAsync(details, token, gpuId, liveOnly: true);

    internal MonitoringApiClient HistoryApi => _liveApi;

    internal bool IsMultiGpuSimulation =>
#if TELEMETRY_DEBUG
        IsSimulation && Simulation.Workstation.Enabled;
#else
        false;
#endif

    internal IMonitoringApi WarningProfileApi => IsMultiGpuSimulation ? Api : _liveApi;

    internal DeviceWarningProfileCatalog? WorkstationCatalog =>
#if TELEMETRY_DEBUG
        IsMultiGpuSimulation ? Simulation.WorkstationCatalog : null;
#else
        null;
#endif

    internal async Task<DeviceWarningProfileCatalog> LoadWarningProfilesAsync(IMonitoringApi api)
    {
#if TELEMETRY_DEBUG
        if (api is Debugging.Api.DebugMonitoringApi)
        {
            return await api.GetDeviceWarningProfilesAsync(StopToken);
        }

        var simulationApi = _simulationApi;
        var request = ++_warningProfileRequest;
#endif

        var catalog = await api.GetDeviceWarningProfilesAsync(StopToken);
        if (catalog.Profiles is null || catalog.Targets is null || catalog.Defaults is null || catalog.AstralDefaults is null)
        {
            throw new InvalidDataException("The monitoring service returned an incomplete warning profile catalog.");
        }

#if TELEMETRY_DEBUG
        if (simulationApi is not null && ReferenceEquals(simulationApi, _simulationApi) && ReferenceEquals(api, _liveApi) && request == _warningProfileRequest && !StopToken.IsCancellationRequested)
        {
            var count = catalog.Profiles.Count(profile => profile.Enabled);
            Simulation.SetWarningProfiles(catalog, count == 1 ? "1 enabled saved warning profile loaded." : $"{count} enabled saved warning profiles loaded.");

            if (IsMultiGpuSimulation)
            {
                OnPropertyChanged(nameof(SimulatedWarningSources));
            }
        }
#endif

        return catalog;
    }
    public ServiceLogClient Logs { get; private set; } = null!;
    public AppearanceViewModel Appearance { get; }
    public CancellationToken StopToken => _stop.Token;
    internal string PreferencesDirectory => _store.DirectoryPath;
    public AppPreferences Preferences { get; private set; }
    public bool ShowHardware { get; set; } = true;
    public bool ShowConfiguration { get; set; }
    public bool ShowPerformanceChart { get; set; }
    public bool ShowFanCurve { get; set; }

    [ObservableProperty]
    public partial string OperationStatus { get; private set; } = "Live monitoring";

    public bool ShowFpsCounter => Preferences.ShowFpsCounter;

    [ObservableProperty]
    public partial string ForegroundFrameRate { get; private set; } = "—";

    [ObservableProperty]
    public partial string ForegroundFrameRateDescription { get; private set; } = "Foreground frames per second";

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public ShellViewModel(PreferencesStore store, AppearanceViewModel appearance, Func<Uri, HttpClient>? createHttpClient = null)
    {
        _store = store;
        _createHttpClient = createHttpClient ?? (address => new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(8) });

        Appearance = appearance;
        Preferences = store.Load();

        Dashboard.DeviceSelected = SelectDisplay;
        Dashboard.DeviceName = DeviceName;
        Dashboard.ComparisonSource = ComparisonFor;

        if (Preferences.RememberDevices)
        {
            foreach (var choice in Preferences.DisplayDevices ?? [])
            {
                if (choice is not null)
                {
                    _liveDisplays[choice.Plugin] = choice;
                }
            }
        }

        if (store.LastError is { } error)
        {
            OperationStatus = error;
        }

        Configuration = new ConfigurationEditorViewModel(() => _liveApi);

        InitializeSettings();
        Connect(Preferences.ServiceAddress);

        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        _displayTimer.Tick += (_, _) => RefreshPresentation();
        _frameRateTimer.Tick += async (_, _) => await Task.WhenAll(RefreshForegroundFrameRateAsync(), RefreshFramePacingAsync());
    }

    private void Connect(string address)
    {
        StopConnection();

        _connectionStop = CancellationTokenSource.CreateLinkedTokenSource(StopToken);

        _http = _createHttpClient(new Uri(address));
        _liveApi = new MonitoringApiClient(_http);
        _liveCatalog = null;
        _liveConfiguration = null;
        OnPropertyChanged(nameof(FleetManagerEnabled));

        RaiseApiChanged();

        Logs = new ServiceLogClient(_http);
        var session = new MonitoringSession(_liveApi);

        using (_recordingModeLock.EnterScope())
        {
            _session = session;
        }

        session.StatusChanged += status => Post(session, () =>
        {
            var newlyConnected = status.Connected && !_connected;

            _connected = status.Connected;

            if (newlyConnected)
            {
                _sentDevices = null;
                _retryDevices = default;
            }

            _liveConnection = status.Message;

            if (IsSimulation)
            {
                return;
            }

            Dashboard.Connection = status.Message;

            if (!status.Connected)
            {
                IdentificationSnapshot = null;

                UpdateForegroundFrameRate(null);
                Recorder.AcceptForegroundFrameRate(null, available: false);

                Dashboard.Disconnect(Preferences);
            }
            else if (newlyConnected)
            {
                _ = Updates.RefreshServiceAsync(StopToken);

                if (ShowConfiguration)
                {
                    _ = RefreshDeviceListsAsync();
                }

                ReadLastWarningShutdown();
            }
        });

        session.CatalogReceived += catalog =>
        {
            UpdateLiveRecorder(session, () => Recorder.SetCatalog(catalog));

            Post(session, () =>
            {
                _liveCatalog = catalog;

#if TELEMETRY_DEBUG
                _simulation?.ReceiveCatalog(catalog);
#endif
                if (!IsSimulation)
                {
                    Dashboard.SetCatalog(catalog);
                    Configuration.SetCatalog(catalog);
                }
            });
        };

        session.ConfigurationReceived += configuration =>
        {
            UpdateLiveRecorder(session, () => Recorder.SetConfiguration(configuration.Configuration));

            Post(session, () =>
            {
                _liveConfiguration = configuration;

                var wasManager = FleetManagerEnabled;
                if (wasManager != FleetManagerEnabled)
                {
                    OnPropertyChanged(nameof(FleetManagerEnabled));
                }

#if TELEMETRY_DEBUG
                _simulation?.ReceiveConfiguration(configuration);
#endif
                if (!IsSimulation)
                {
                    Dashboard.SetConfiguration(configuration);
                    Configuration.Receive(configuration);
                }
            });
        };

        session.SnapshotReceived += snapshot =>
        {
            if (ReferenceEquals(Volatile.Read(ref _session), session))
            {
                using (_recordingModeLock.EnterScope())
                {
                    if (ReferenceEquals(_session, session) && !IsSimulation)
                    {
                        Recorder.Accept(snapshot);
                    }
                }

                QueueSafeguardNotifications(session, snapshot);
            }
        };

        if (_started)
        {
            StartConnection();
        }
    }

    private void UpdateLiveRecorder(MonitoringSession session, Action update)
    {
        using (_recordingModeLock.EnterScope())
        {
            if (ReferenceEquals(_session, session) && !IsSimulation)
            {
                update();
            }
        }
    }

    public DashboardViewModel Dashboard { get; } = new();
    public PerformanceRecorder Recorder { get; } = new();

    public ConfigurationEditorViewModel Configuration =>
#if TELEMETRY_DEBUG
        _simulationConfiguration ??
#endif
        field;
    public IMonitoringApi Api =>
#if TELEMETRY_DEBUG
        (IMonitoringApi?)Volatile.Read(ref _simulationApi) ??
#endif
        _liveApi;

    public bool IsSimulation => !ReferenceEquals(Api, _liveApi);

    internal IEnumerable<string> SimulatedWarningSources
    {
        get
        {

#if TELEMETRY_DEBUG
            if (IsSimulation)
            {
                return Simulation.Plugins.Where(plugin => plugin is
                    { IsSimulated: true, Installed: true, Enabled: true, State: Contracts.Enums.PluginState.Ready }).Select(plugin => plugin.Id);
            }
#endif
            return [];
        }
    }

    public bool CanOpenWireViewSettings =>
#if TELEMETRY_DEBUG
        !IsSimulation || Simulation.FindWireView(Dashboard.Panels.FirstOrDefault(panel => panel.IsWireView)?.DisplayedDeviceId) is not null;
#else
        true;
#endif

    private void RaiseApiChanged()
    {
        OnPropertyChanged(nameof(Api));
        OnPropertyChanged(nameof(IsSimulation));
        OnPropertyChanged(nameof(SimulatedWarningSources));
        OnPropertyChanged(nameof(CanOpenWireViewSettings));
    }

    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _displayTimer.Start();

        _frameRateTimer.Start();

        StartConnection();

        if (OperatingSystem.IsWindows())
        {
            _ = LoadSafeguardHistoryAsync();
        }

        await Appearance.LoadAsync(Preferences.Theme);

        _updateTimer.Start();
        _ = Updates.CheckAsync(false, StopToken);
    }

    private void StartConnection()
    {
        var session = _session;
        var token = _connectionStop!.Token;

        _connectionTask = Task.Run(async () =>
        {
            try
            {
                await session.RunAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The session was replaced or the app is closing.
            }
            catch (Exception error)
            {
                Post(session, () =>
                {
                    _liveConnection = $"Monitoring stopped. {error.Message}";
                    OperationStatus = _liveConnection;
                    if (!IsSimulation)
                    {
                        Dashboard.Connection = _liveConnection;
                    }
                });
            }
        }, token);
    }

    private void StopConnection()
    {
        if (_connectionStop is { } stop)
        {
            stop.Cancel();

            _ = ReleaseConnectionAsync(_connectionTask, stop, _http);
            _connectionStop = null;

            Recorder.AcceptForegroundFrameRate(null, available: false);
        }
    }

    private static async Task ReleaseConnectionAsync(Task connection, CancellationTokenSource stop, HttpClient client)
    {
        try
        {
            await connection.ConfigureAwait(false);
        }
        finally
        {
            stop.Dispose();
            client.Dispose();
        }
    }

    public void SetVisible(bool visible)
    {
        _frameRateVisible = visible;
        ClearHiddenFrameRate();

        if (visible)
        {
            _displayTimer.Start();
            RefreshPresentation(force: true);
        }
        else
        {
            _displayTimer.Stop();
        }
    }

    private void ClearHiddenFrameRate()
    {
        if (!_frameRateVisible || !ShowFpsCounter)
        {
            UpdateForegroundFrameRate(null);
        }
    }

    private static int GetDesktopSession()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    private async Task RefreshForegroundFrameRateAsync()
    {
        var displayFps = _frameRateVisible && ShowFpsCounter;
        var chartNeedsFps = !IsSimulation && ((_frameRateVisible && ShowPerformanceChart) || Recorder.IsRecordingForegroundFrameRate);

        if (_readingFrameRate || (!displayFps && !chartNeedsFps))
        {
            return;
        }

        if (_desktopSession <= 0 || !_connected || _connectionStop is not { } connection || _http.BaseAddress is not { IsLoopback: true })
        {
            UpdateForegroundFrameRate(null);
            return;
        }

        _readingFrameRate = true;

        double? value = null;
        var isDisplayRefreshRate = false;
        var available = false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            using var response = await _http.GetAsync($"{ServiceRoutes.ForegroundFrameRate}/{_desktopSession}?includeDisplay=true", timeout.Token);

            available = response.StatusCode == HttpStatusCode.NoContent;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var body = await response.Content.ReadAsStringAsync(timeout.Token);
                if (double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) && double.IsFinite(fps) && fps > 0)
                {
                    available = true;
                    value = fps;
                    isDisplayRefreshRate = response.Headers.TryGetValues(ServiceRoutes.ForegroundFrameRateUnitHeader, out var units)
                                           && units.Contains("Hz", StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _readingFrameRate = false;

            if (!_disposed && _connected && ReferenceEquals(connection, _connectionStop))
            {
                if (_frameRateVisible && ShowFpsCounter)
                {
                    UpdateForegroundFrameRate(value, isDisplayRefreshRate);
                }

                if (!IsSimulation)
                {
                    Recorder.AcceptForegroundFrameRate(value, available, isDisplayRefreshRate);
                }
            }
        }
    }

    internal async Task StopPerformanceRecordingAsync()
    {
        var capture = Recorder.GetFramePacingCapture();
        if (capture is null)
        {
            Recorder.Stop();
            return;
        }

        await _pacingRequest;
        while (!_pacingRequest.IsCompleted)
        {
            await _pacingRequest;
        }

        if (Recorder.GetFramePacingCapture() == capture)
        {
            await (_pacingRequest = ReadFramePacingAsync(flush: true));
        }

        Recorder.StopFramePacingCapture(capture.Value);
    }

    private Task RefreshFramePacingAsync() =>
        _pacingRequest.IsCompleted ? (_pacingRequest = ReadFramePacingAsync()) : _pacingRequest;

    private async Task ReadFramePacingAsync(bool flush = false)
    {
        if (Recorder.GetFramePacingCapture() is not { } capture || _desktopSession <= 0 || !_connected || _connectionStop is not { } connection ||
            _http.BaseAddress is not { IsLoopback: true })
        {
            return;
        }

        if (_framePacingCapture != capture)
        {
            _framePacingCapture = capture;
            _framePacingInstance = null;
            _framePacingSequence = 0;
        }

        try
        {
            var route = $"{ServiceRoutes.FramePacing}/{_desktopSession}?capture={capture:D}&after={_framePacingSequence}";
            if (_framePacingInstance is { } instance)
            {
                route += $"&instance={instance:D}";
            }

            if (flush)
            {
                route += "&flush=true";
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            var page = await _http.GetFromJsonAsync<FramePacingPage>(route, timeout.Token);
            if (page is not null && !_disposed && _connected && ReferenceEquals(connection, _connectionStop) && Recorder.GetFramePacingCapture() == capture)
            {
                _framePacingInstance = page.Instance;
                _framePacingSequence = page.LastSequence;

                Recorder.AcceptFramePacing(capture, page);
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ObjectDisposedException or JsonException)
        {
        }
    }

    private void UpdateForegroundFrameRate(double? value, bool isDisplayRefreshRate = false)
    {
        ForegroundFrameRate = value?.ToString("0", CultureInfo.CurrentCulture) ?? "—";

        ForegroundFrameRateDescription = isDisplayRefreshRate
            ? $"Display refresh rate fallback ({ForegroundFrameRate} Hz)"
            : "Foreground frames per second";
    }

    public void RefreshPresentation(bool force = false)
    {
#if TELEMETRY_DEBUG
        var snapshot = IsSimulation ? _simulatedSnapshot : _session.Latest;
#else
        var snapshot = _session.Latest;
#endif
        if ((!_connected && !IsSimulation) || snapshot is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!force && ReferenceEquals(snapshot, IdentificationSnapshot))
        {
            if (now >= _nextFreshnessCheck)
            {
                Dashboard.RefreshFreshness(now, Preferences);
                _nextFreshnessCheck = now.AddSeconds(1);
            }

            return;
        }

        IdentificationSnapshot = snapshot;

        CheckAssociations(snapshot, now);
        _nextFreshnessCheck = now.AddSeconds(1);

        var detailPanelId = ShowFanCurve ? MsiIdentity.Id : Dashboard.SelectedPanel?.Id;
        var updateDetails = ShowFanCurve || (ShowHardware && detailPanelId is not null);

        RestoreDisplays();
        Dashboard.Apply(snapshot, Preferences, now, updateDetails, detailPanelId);

        _ = PublishDisplaysAsync(now);

        if (Dashboard.Panels.FirstOrDefault(panel => panel.IsWireView) is { IsReporting: true, CanReadDevice: true, DeviceConfiguration: null, DisplayedDeviceId: { } deviceId } wireView
            && CanOpenWireViewSettings && _connectionStop is { } connection)
        {
            _ = wireView.EnsureDeviceConfigurationAsync(token => Api.GetWireViewConfigurationAsync(deviceId, token), now, connection.Token);
        }

        if (ShowConfiguration)
        {
            Configuration.SetAvailableSensors(snapshot);
        }
    }

    public void SetPinMetric(PinMetric metric)
    {
        Preferences = Preferences with { PinMetric = metric };
        RefreshPresentation(force: true);
    }

    public void SetPreferences(AppPreferences preferences)
    {
        var fpsVisibilityChanged = preferences.ShowFpsCounter != Preferences.ShowFpsCounter;
        var synchronize = preferences.SynchronizeDevices && !Preferences.SynchronizeDevices;

        Preferences = preferences;

        if (synchronize)
        {
            SynchronizeSelection();
        }

        if (fpsVisibilityChanged)
        {
            OnPropertyChanged(nameof(ShowFpsCounter));
            ClearHiddenFrameRate();
        }

        Updates.Configure(preferences.AutomaticallyCheckForUpdates, preferences.UpdateFrequency);
        Appearance.SetTheme(preferences.Theme);

        ApplyVisualPreferences(preferences);
        PreferencesChanged?.Invoke(preferences);

        RefreshPresentation(force: true);
    }

    public Task SavePreferencesAsync() => RunAsync(() => PersistPreferencesAsync(Preferences), "Settings saved.");

    [RelayCommand]
    private Task RestartPluginAsync(string id) => RunAsync(() => Api.RestartPluginAsync(id, StopToken), "Plugin restarted.");

    public Task RestartServiceAsync() => RunAsync(() => Api.RestartServiceAsync(StopToken), "Backend service restart requested.");

    public async Task RunAsync(Func<Task> action, string? success = null, Action<string>? showError = null)
    {
        if (_disposed || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await action();
            if (success is not null)
            {
                OperationStatus = success;
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException
            or MonitoringApiException or OperationCanceledException or ArgumentException or InvalidDataException or NotSupportedException
            or JsonException or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
        {
            OperationStatus = error.Message;
            showError?.Invoke(error.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Post(MonitoringSession session, Action update) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && ReferenceEquals(_session, session))
            {
                update();
            }
        });

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _displayTimer.Stop();
        _frameRateTimer.Stop();

#if TELEMETRY_DEBUG
        StopSimulation();
#endif
        _stop.Cancel();
        StopConnection();

        _updateTimer.Stop();

        Updates.Cancel();
        _updateHttp.Dispose();
    }
}
