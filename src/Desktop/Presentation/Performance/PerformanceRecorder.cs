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
    public const string ImportedStatus = "Imported recording.";

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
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
            lock (_gate)
            {
                return _recording && _traces.GetValueOrDefault(PerformanceTrace.ForegroundFrameRateIdentity.Key)?.Selected == true;
            }
        }
    }

    public void AcceptForegroundFrameRate(double? value, bool available, bool isDisplayRefreshRate = false)
    {
        lock (_gate)
        {
            if (_mode != "live")
            {
                return;
            }

            var identity = PerformanceTrace.ForegroundFrameRateIdentity;
            var now = _clock.GetUtcNow();

            if (!_traces.TryGetValue(identity.Key, out var state))
            {
                if (!available || _traces.Count >= 256)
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
            if (!_traces.TryGetValue(desktopIdentity.Key, out var desktop) && isDisplayRefreshRate && valid.HasValue && _traces.Count < 256)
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
        lock (_gate)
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
        lock (_gate)
        {
            foreach (var plugin in catalog.Plugins)
            {
                _sourceNames.TryAdd(plugin.Id, plugin.Name);
            }
        }
    }

    public void SwitchMode(string mode)
    {
        lock (_gate)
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
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            UpdateMsiConnectors(snapshot, now);

            var ready = snapshot.Plugins
                .Where(plugin => plugin.State == PluginState.Ready)
                .Select(plugin => plugin.PluginId)
                .ToHashSet(StringComparer.Ordinal);

            var found = new HashSet<string>(StringComparer.Ordinal);
            UpdateDuration();

            var gpuSources = GpuSources(snapshot);
            UpdateGpuDetails(snapshot, IsUsable);

            foreach (var reading in ChartReadings(snapshot, IsUsable))
            {
                var identity = reading.Identity;
                var settings = _settings.GetValueOrDefault(identity.PluginId);
                var usable = IsUsable(reading);
                var source = gpuSources.GetValueOrDefault(identity.DeviceId);

                if (identity.PluginId is not (AsusIdentity.Id or NvidiaIdentity.Id) || source is null)
                {
                    source = _sourceNames.GetValueOrDefault(identity.PluginId, identity.PluginId);
                }

                if (!_traces.TryGetValue(identity.Key, out var state))
                {
                    if (!usable || !IsActiveConnector(identity) || _traces.Count >= 256)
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

                if (!state.Imported && state.Trace.Source != source)
                {
                    var definition = PerformanceTrace.Create(reading, source, 0)!;
                    state.Trace = definition with { Color = state.Trace.Color };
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
        lock (_gate)
        {
            MarkUnavailable();
        }

        Changed?.Invoke();
    }

    public void Select(string key, bool selected)
    {
        lock (_gate)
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
        lock (_gate)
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
        lock (_gate)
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
        lock (_gate)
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
        lock (_gate)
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
        lock (_gate)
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

        lock (_gate)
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
