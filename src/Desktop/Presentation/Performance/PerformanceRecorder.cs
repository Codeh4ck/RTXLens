using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.Msi.Contracts;
using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;

namespace RTXLens.Presentation.Performance;

public sealed partial class PerformanceRecorder(TimeProvider? timeProvider = null, int maximumSamples = 2_000_000)
{
    internal const int MaximumTraces = 1024;

    private readonly Dictionary<(string Plugin, string Address, string? Connector), TraceDevice> _devices = [];
    private sealed record TraceDevice(string? HardwareId, string? GpuId, string? GpuName, string? Label);

    public void SetDevices(AssociationOverview? overview, HashSet<MonitorSource> automatic)
    {
        using (_recordingLock.EnterScope())
        {
            _devices.Clear();

            if (overview is null)
            {
                return;
            }

            var devices = overview.Inventory.Devices;
            var gpus = devices.Where(item => item.PluginId == NvidiaIdentity.Id).ToArray();

            foreach (var device in devices)
            {
                var peers = devices.Where(item => item.PluginId == device.PluginId).ToArray();
                var number = Array.IndexOf(peers, device) + 1;

                if (device.PluginId == NvidiaIdentity.Id)
                {
                    var name = CardName(device);
                    var info = new TraceDevice(device.HardwareId, device.HardwareId, name, name);

                    _devices[(device.PluginId, device.DeviceId, null)] = info;
                    _devices[(AsusIdentity.Id, device.DeviceId, null)] = info;

                    continue;
                }

                foreach (var port in device.Connectors.Cast<string?>().Prepend(null))
                {
                    var gpu = overview.Resolve(device.PluginId, device.DeviceId, port);
                    if (device.HardwareId is { } id && automatic.Contains(new(device.PluginId, id, port)) && gpus is [var only])
                    {
                        gpu = only;
                    }

                    var name = gpu is null ? null : CardName(gpu);
                    var label = peers.Length > 1 ? $"#{number}" : null;

                    if (gpu is not null && gpus.Length > 1)
                    {
                        label = label is null ? name : $"{label} · {name}";
                    }

                    _devices[(device.PluginId, device.DeviceId, port)] = new(device.HardwareId, gpu?.HardwareId, name, label);
                }
            }

            string CardName(HardwareDevice gpu) => gpus.Length > 1 ? $"GPU {Array.IndexOf(gpus, gpu) + 1} · {overview.GpuName(gpu)}" : overview.GpuName(gpu);
        }
    }

    public const string ImportedStatus = "Imported recording.";

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly Lock _recordingLock = new();
    private readonly Dictionary<string, TraceState> _traces = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _sourceNames = new(StringComparer.Ordinal)
    {
        [AsusIdentity.Id] = "ROG Astral",
        [WireViewIdentity.Id] = "WireView Pro II",
        [MsiIdentity.Id] = "MSI PSU",
        [NvidiaIdentity.Id] = "NVIDIA"
    };

    private Dictionary<string, PluginSettings> _settings = new(StringComparer.Ordinal);
    private string _sessionId = Guid.NewGuid().ToString("N");
    private DateTimeOffset? _startedAt;
    private long _startedTimestamp;
    private double _duration;
    private bool _recording;
    private long _sampleCount;
    private string _status = "Choose metrics and sources to record.";
    private string _mode = "live";

    public event Action? Changed;

    public bool IsRecordingForegroundFrameRate
    {
        get
        {
            using (_recordingLock.EnterScope())
            {
                return _recording && _traces.GetValueOrDefault(PerformanceTrace.ForegroundFrameRateIdentity.Key)?.Selected == true;
            }
        }
    }

    public void AcceptForegroundFrameRate(double? value, bool available, bool isDisplayRefreshRate = false)
    {
        using (_recordingLock.EnterScope())
        {
            if (_mode != "live")
            {
                return;
            }

            var identity = PerformanceTrace.ForegroundFrameRateIdentity;
            var now = _clock.GetUtcNow();

            if (!_traces.TryGetValue(identity.Key, out var state))
            {
                if (!available || _traces.Count >= MaximumTraces)
                {
                    return;
                }

                state = CreateFrameRateTrace(identity, _traces.Count, now);
                _traces.Add(state.Trace.Key, state);
            }

            SetFramePacingAvailability(available, now);

            var valid = available && value is > 0 and { } reading && double.IsFinite(reading) ? value : null;

            state.Available = available;
            state.LastSeen = now;

            UpdateDuration();
            Capture(state, isDisplayRefreshRate ? null : valid);

            var desktopIdentity = PerformanceTrace.DesktopFrameRateIdentity;
            if (!_traces.TryGetValue(desktopIdentity.Key, out var desktop) && isDisplayRefreshRate && valid.HasValue && _traces.Count < MaximumTraces)
            {
                desktop = CreateFrameRateTrace(desktopIdentity, _traces.Count, now);
                desktop.Selected = state.Selected;

                _traces.Add(desktop.Trace.Key, desktop);
            }

            if (desktop is not null)
            {
                desktop.Available = available;
                desktop.LastSeen = now;

                Capture(desktop, isDisplayRefreshRate ? valid : null);
            }

            void Capture(TraceState target, double? sample)
            {
                if (sample is { } number)
                {
                    RecordSample(target, now, number);
                }
                else
                {
                    AddGap(target);
                }
            }
        }

        Changed?.Invoke();
    }

    public void SetConfiguration(ServiceConfiguration configuration)
    {
        using (_recordingLock.EnterScope())
        {
            _settings = new(configuration.Plugins, StringComparer.Ordinal);

            foreach (var state in _traces.Values.Where(state => !IsTraceEnabled(state)))
            {
                state.Available = false;
                AddGap(state);
            }
        }

        Changed?.Invoke();
    }

    public void SetCatalog(PluginCatalog catalog)
    {
        using (_recordingLock.EnterScope())
        {
            foreach (var plugin in catalog.Plugins)
            {
                _sourceNames.TryAdd(plugin.Id, plugin.Name);
            }
        }
    }

    public void SwitchMode(string mode)
    {
        using (_recordingLock.EnterScope())
        {
            if (_mode == mode)
            {
                return;
            }

            if (_recording)
            {
                StopCore("Recording stopped because the telemetry mode changed.");
            }

            MarkUnavailable();

            _devices.Clear();
            _astralDevices.Clear();
            _reportedReasons.Clear();

            _mode = mode;
            RemoveUnusedSimulationTraces();
        }

        Changed?.Invoke();
    }

    private void RemoveUnusedSimulationTraces()
    {
        if (_mode != "live")
        {
            return;
        }

        // Retain captured traces for plots and export until the recording is cleared or replaced
        foreach (var state in _traces.Values.Where(state => state is { SimulationOnly: true, Imported: false, Samples.Count: 0 }).ToArray())
        {
            _traces.Remove(state.Trace.Key);
        }
    }

    public void Accept(SensorSnapshot snapshot)
    {
        using (_recordingLock.EnterScope())
        {
            var now = _clock.GetUtcNow();

            if (snapshot.AdditionalSensors.Length > 0)
            {
                snapshot = snapshot with { Sensors = [.. snapshot.AllSensors()], AdditionalSensors = [] };
            }

            UpdateMsiConnectors(snapshot, now);

            var ready = snapshot.Plugins
                .Where(plugin => plugin.State == PluginState.Ready)
                .Select(plugin => plugin.PluginId)
                .ToHashSet(StringComparer.Ordinal);

            var found = new HashSet<string>(StringComparer.Ordinal);
            UpdateDuration();

            var gpuSources = GpuSources(snapshot);

            var multiple = snapshot.Sensors
                .Select(item => item.Identity)
                .GroupBy(id => id.PluginId)
                .Where(group => group.Select(id => id.DeviceId).Distinct().Skip(1).Any())
                .Select(group => group.Key)
                .ToHashSet();

            UpdateGpuDetails(snapshot, IsUsable);

            foreach (var reading in ChartReadings(snapshot, IsUsable))
            {
                var identity = reading.Identity;
                var settings = _settings.GetValueOrDefault(identity.PluginId);
                var usable = IsUsable(reading);
                var device = _devices.GetValueOrDefault((identity.PluginId, identity.DeviceId, identity.ConnectorId));
                var source = gpuSources.GetValueOrDefault(identity.DeviceId);

                if (identity.PluginId is not (AsusIdentity.Id or NvidiaIdentity.Id) || source is null)
                {
                    source = _sourceNames.GetValueOrDefault(identity.PluginId, identity.PluginId);

                    if (device?.Label is { } label)
                    {
                        source += $" · {label}";
                    }
                    else if (multiple.Contains(identity.PluginId))
                    {
                        source += $" · {identity.DeviceId[..Math.Min(identity.DeviceId.Length, 120)]}";
                    }
                }

                if (!_traces.TryGetValue(identity.Key, out var state))
                {
                    if (!usable || !IsActiveConnector(identity) || _traces.Count >= MaximumTraces)
                    {
                        continue;
                    }

                    var trace = PerformanceTrace.Create(reading, source, _traces.Count);
                    if (trace is null)
                    {
                        continue;
                    }

                    state = new TraceState(trace) { SimulationOnly = _mode == "simulation" };
                    _traces.Add(trace.Key, state);
                }

                if (_mode == "live")
                {
                    state.SimulationOnly = false;
                }

                if (_recording && state.Samples.Count > 0 && !state.Imported &&
                    ((state.Trace.HardwareId is { } original && device?.HardwareId != original) ||
                     (state.Trace.GpuId is { } gpuId && device?.GpuId != gpuId)))
                {
                    state.Available = false;

                    AddGap(state);
                    continue;
                }

                if (!state.Imported && state.Trace.Source != source)
                {
                    var definition = PerformanceTrace.Create(reading, source, 0)!;
                    state.Trace = state.Trace with { Source = definition.Source, Label = definition.Label };
                }

                if (!state.Imported && (state.Trace.HardwareId != device?.HardwareId || state.Trace.GpuId != device?.GpuId
                    || state.Trace.GpuName != device?.GpuName))
                {
                    state.Trace = state.Trace with { HardwareId = device?.HardwareId, GpuId = device?.GpuId, GpuName = device?.GpuName };
                }

                usable &= IsActiveConnector(identity) || state.Samples.Count > 0;

                found.Add(identity.Key);

                state.Available = usable;
                state.LastSeen = reading.ObservedAt;
                state.StaleAfter = TimeSpan.FromMilliseconds(settings?.StaleAfterMs ?? 5000);

                if (!usable)
                {
                    AddGap(state);
                    continue;
                }

                if (!RecordSample(state, reading.ObservedAt, state.Trace.ConvertValue(reading.Value!.Value)))
                {
                    break;
                }
            }

            bool IsUsable(SensorReading reading) =>
                _settings.GetValueOrDefault(reading.Identity.PluginId) is { Enabled: true } settings
                && ready.Contains(reading.Identity.PluginId)
                && reading is { Quality: ReadingQuality.Valid, Value: { } value } && double.IsFinite(value)
                && reading.ObservedAt <= now && now - reading.ObservedAt <= TimeSpan.FromMilliseconds(settings.StaleAfterMs);

            foreach (var state in _traces.Values.Where(state => !state.Trace.UsesFrameRateFeed && !found.Contains(state.Trace.Key)))
            {
                state.Available = false;
                AddGap(state);
            }
        }

        Changed?.Invoke();
    }

    public void MarkDisconnected()
    {
        using (_recordingLock.EnterScope())
        {
            MarkUnavailable();
        }

        Changed?.Invoke();
    }

    public void Select(string key, bool selected)
    {
        using (_recordingLock.EnterScope())
        {
            if (!SetSelection(key, selected))
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    public void Start()
    {
        using (_recordingLock.EnterScope())
        {
            if (_recording)
            {
                return;
            }

            RefreshAvailability();
            if (!_traces.Values.Any(state => state is { Selected: true, Available: true } && IsActiveConnector(state.Trace)))
            {
                throw new InvalidOperationException("Select at least one available metric before recording.");
            }

            _sessionId = Guid.NewGuid().ToString("N");
            _startedAt = _clock.GetUtcNow();
            _startedTimestamp = _clock.GetTimestamp();
            _framePacingStream = null;
            _framePacingFrom = _startedAt.Value;

            _duration = 0;
            _sampleCount = 0;

            foreach (var state in _traces.Values)
            {
                state.Samples.Clear();
                state.RecordedTrace = null;
                state.DisplayCache = null;
                state.Imported = false;
                state.Available &= IsActiveConnector(state.Trace);
                state.LastRecorded = null;
                state.HasOpenLine = false;
            }

            RemoveUnusedSimulationTraces();

            _sessionDetails = new(_liveDetails);
            _recording = true;
            _status = _mode == "live" ? "Recording" : "Recording simulated telemetry";
        }

        Changed?.Invoke();
    }

    public void Stop()
    {
        using (_recordingLock.EnterScope())
        {
            if (_recording)
            {
                StopCore("Recording complete.");
            }
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        using (_recordingLock.EnterScope())
        {
            if (_recording)
            {
                throw new InvalidOperationException("Stop recording before clearing the session.");
            }

            RefreshAvailability();
            foreach (var key in _traces.Where(pair => pair.Value.Imported && !pair.Value.Available).Select(pair => pair.Key).ToArray())
            {
                _traces.Remove(key);
            }

            foreach (var state in _traces.Values)
            {
                state.Samples.Clear();
                state.RecordedTrace = null;
                state.DisplayCache = null;
                state.Imported = false;
                state.Available &= IsActiveConnector(state.Trace);
                state.LastRecorded = null;
                state.HasOpenLine = false;
            }

            RemoveUnusedSimulationTraces();

            _sessionId = Guid.NewGuid().ToString("N");
            _sessionDetails.Clear();
            _startedAt = null;
            _duration = 0;
            _sampleCount = 0;
            _status = "Choose metrics and sources to record.";
        }

        Changed?.Invoke();
    }

    public PerformanceChartFrame ReadFrame(string? previousSessionId, IDictionary<string, int> cursors, bool includeSamples = true, bool includeDisabled = false)
    {
        using (_recordingLock.EnterScope())
        {
            RefreshAvailability();
            UpdateDuration();

            if (previousSessionId != _sessionId)
            {
                cursors.Clear();
            }

            var visible = _traces.Values
                .Where(state => includeDisabled || state.Imported || (IsTraceEnabled(state) && (state.Samples.Count > 0 || IsActiveConnector(state.Trace))))
                .ToArray();

            var visibleKeys = visible.Select(state => state.Trace.Key).ToHashSet(StringComparer.Ordinal);

            foreach (var key in cursors.Keys.Where(key => !visibleKeys.Contains(key)).ToArray())
            {
                cursors.Remove(key);
            }

            var series = visible.Select(state =>
            {
                var offset = Math.Clamp(cursors.TryGetValue(state.Trace.Key, out var recorded) ? recorded : 0, 0, state.Samples.Count);
                var samples = includeSamples ? state.Samples.GetRange(offset, state.Samples.Count - offset).ToArray() : [];

                if (includeSamples)
                {
                    cursors[state.Trace.Key] = state.Samples.Count;
                }

                return new PerformanceSeries(state.RecordedTrace ?? state.Trace, state.Selected, state.Available, offset, state.Samples.Count,
                    samples) { SelectorTrace = state.SimulationOnly && _mode == "live" && !state.Imported ? null : state.Trace };
            }).ToArray();

            return new(_sessionId, _startedAt, _duration, _recording, _sampleCount, _status, series)
            {
                GpuDetails = [.. (_startedAt is null ? _liveDetails : _sessionDetails).Values]
            };
        }
    }

    public PerformanceChartFrame CompletedSession()
    {
        using (_recordingLock.EnterScope())
        {
            if (_recording || _sampleCount == 0)
            {
                throw new InvalidOperationException("Stop a recording with captured samples before exporting.");
            }

            var frame = ReadFrame(null, new Dictionary<string, int>(), includeDisabled: true);
            var captured = frame.Series.Where(series => series.Count > 0).ToArray();

            var devices = captured
                .Where(series => series.Trace.Identity.PluginId is AsusIdentity.Id or NvidiaIdentity.Id)
                .Select(series => series.Trace.DeviceId)
                .ToHashSet(StringComparer.Ordinal);

            return frame with { Series = captured, GpuDetails = [.. frame.GpuDetails.Where(detail => devices.Contains(detail.DeviceId))] };
        }
    }

    public void Import(PerformanceChartFrame session)
    {
        PerformanceRecordingFile.Validate(session);

        using (_recordingLock.EnterScope())
        {
            if (_recording)
            {
                throw new InvalidOperationException("Stop the current recording before importing another session.");
            }

            RefreshAvailability();

            var existing = new Dictionary<string, TraceState>(_traces, StringComparer.Ordinal);
            var imported = new Dictionary<string, TraceState>(StringComparer.Ordinal);

            foreach (var series in session.Series)
            {
                var live = existing.GetValueOrDefault(series.Trace.Key);

                var state = new TraceState(series.Trace)
                {
                    Selected = series.Selected,
                    Imported = true,
                    SimulationOnly = live?.SimulationOnly ?? false,
                    Available = live?.Available ?? false,
                    LastSeen = live?.LastSeen ?? DateTimeOffset.MinValue,
                    StaleAfter = live?.StaleAfter ?? TimeSpan.FromSeconds(5)
                };

                state.Samples.AddRange(series.Samples);
                imported.Add(series.Trace.Key, state);
            }

            var colors = imported.Values.Select(state => state.Trace.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var colorIndex = imported.Count;

            foreach (var live in existing.Values.Where(state => state.Available && !imported.ContainsKey(state.Trace.Key)))
            {
                var trace = live.Trace;
                while (!colors.Add(trace.Color) && !trace.IsDesktopFrameRate)
                {
                    trace = trace with { Color = PerformanceTrace.ColorFor(colorIndex++) };
                }

                imported.Add(live.Trace.Key, new TraceState(trace)
                {
                    Available = true,
                    SimulationOnly = live.SimulationOnly,
                    LastSeen = live.LastSeen,
                    StaleAfter = live.StaleAfter
                });
            }

            var primaryIdentity = PerformanceTrace.ForegroundFrameRateIdentity;
            if (imported.GetValueOrDefault(PerformanceTrace.DesktopFrameRateIdentity.Key) is { } desktop)
            {
                if (!imported.TryGetValue(primaryIdentity.Key, out var primary))
                {
                    primary = CreateFrameRateTrace(primaryIdentity, colorIndex, _clock.GetUtcNow());
                    primary.Imported = true;
                    imported.Add(primary.Trace.Key, primary);
                }

                primary.Selected |= desktop.Selected;
                desktop.Selected = primary.Selected;
            }

            _traces.Clear();

            foreach (var (key, state) in imported)
            {
                _traces.Add(key, state);
            }

            _sessionId = Guid.NewGuid().ToString("N");
            _sessionDetails = session.GpuDetails.ToDictionary(detail => (detail.DeviceId, detail.Metric));

            _startedAt = session.StartedAt;
            _duration = session.DurationSeconds;
            _sampleCount = session.SampleCount;
            _status = ImportedStatus;
        }

        Changed?.Invoke();
    }

    private static TraceState CreateFrameRateTrace(SensorIdentity identity, int colorIndex, DateTimeOffset now)
    {
        var reading = new SensorReading(identity, SensorUnits.For(identity.Metric), null, now);
        return new(PerformanceTrace.Create(reading, "Windows", colorIndex)!) { StaleAfter = TimeSpan.FromSeconds(4) };
    }

    private bool IsTraceEnabled(TraceState state) => state.Trace.UsesFrameRateFeed
        || _settings.GetValueOrDefault(state.Trace.Identity.PluginId)?.Enabled == true;

    private bool RecordSample(TraceState state, DateTimeOffset observedAt, double value)
    {
        if (!_recording || !state.Selected || observedAt < _startedAt || (state.LastRecorded is { } last && observedAt <= last))
        {
            return true;
        }

        if (state.LastRecorded is { } previous && observedAt - previous > state.StaleAfter)
        {
            AddGap(state);
        }

        if (_sampleCount >= maximumSamples)
        {
            StopCore("Recording stopped at the session storage limit. Export this session before starting another.");
            return false;
        }

        state.Samples.Add(new((observedAt - _startedAt!.Value).TotalSeconds, value));
        state.LastRecorded = observedAt;
        state.HasOpenLine = true;

        _sampleCount++;

        return true;
    }

    private void RefreshAvailability()
    {
        var now = _clock.GetUtcNow();
        foreach (var state in _traces.Values.Where(state => state.Available && now - state.LastSeen > state.StaleAfter))
        {
            state.Available = false;
            AddGap(state);
        }
    }

    private void MarkUnavailable()
    {
        _liveDetails.Clear();
        _activeMsiConnectors.Clear();

        foreach (var state in _traces.Values)
        {
            state.Available = false;
            AddGap(state);
        }
    }

    private void AddGap(TraceState state)
    {
        if (!_recording || !state.HasOpenLine)
        {
            return;
        }

        var seconds = state.Samples.Count == 0 ? 0 : state.Samples[^1].Seconds;

        state.Samples.Add(new(seconds, null));
        state.HasOpenLine = false;
    }

    private void UpdateDuration()
    {
        if (_recording)
        {
            _duration = Math.Max(_duration, _clock.GetElapsedTime(_startedTimestamp).TotalSeconds);
        }
    }

    private void StopCore(string message)
    {
        UpdateDuration();
        _recording = false;
        _status = message;

        // Freeze plot and export labels while the picker follows the current hardware
        foreach (var state in _traces.Values.Where(state => state.Samples.Count > 0))
        {
            state.RecordedTrace = state.Trace;
        }
    }

    private sealed class TraceState(PerformanceTrace trace)
    {
        public PerformanceTrace Trace { get; set; } = trace;
        public PerformanceTrace? RecordedTrace { get; set; }
        public bool Selected { get; set; }
        public bool Imported { get; set; }
        public bool SimulationOnly { get; set; }
        public bool Available { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public TimeSpan StaleAfter { get; set; }
        public DateTimeOffset? LastRecorded { get; set; }
        public bool HasOpenLine { get; set; }
        public List<PerformanceSample> Samples { get; } = [];
        public (int Count, double Start, double End, int Width, PerformanceSample[] Points)? DisplayCache { get; set; }
    }
}
