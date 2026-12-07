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
    private Dictionary<string, PluginSettings> _settings = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _sourceNames = new(StringComparer.Ordinal)
    {
        [AsusIdentity.Id] = "ROG Astral",
        [WireViewIdentity.Id] = "WireView Pro II",
        [MsiIdentity.Id] = "MSI PSU",
        [NvidiaIdentity.Id] = "NVIDIA"
    };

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

    public void AcceptForegroundFrameRate(double? measuredFps, bool available)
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

                var reading = new SensorReading(identity, SensorUnit.FramesPerSecond, null, now);
                var trace = PerformanceTrace.Create(reading, "Windows", _traces.Count)!;

                state = new TraceState(trace) { StaleAfter = TimeSpan.FromSeconds(4) };

                _traces.Add(trace.Key, state);
            }

            state.Available = available;
            state.LastSeen = now;

            if (available && measuredFps is > 0 and { } value && double.IsFinite(value))
            {
                UpdateDuration();
                RecordSample(state, now, value);
            }
            else
            {
                AddGap(state);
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
            _mode = mode;
        }

        Changed?.Invoke();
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

                    state = new TraceState(trace);
                    _traces.Add(trace.Key, state);
                }

                if (!state.Imported && (_recording || state.Samples.Count == 0) && state.Trace.Source != source)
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

            foreach (var state in _traces.Values.Where(state => !state.Trace.IsForegroundFrameRate && !found.Contains(state.Trace.Key)))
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
            if (!_traces.TryGetValue(key, out var state) || state.Selected == selected)
            {
                return;
            }

            if (!selected)
            {
                AddGap(state);
            }

            state.Selected = selected;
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

            _duration = 0;
            _sampleCount = 0;

            foreach (var state in _traces.Values)
            {
                state.Samples.Clear();
                state.DisplayCache = null;
                state.Imported = false;
                state.Available &= IsActiveConnector(state.Trace);
                state.LastRecorded = null;
                state.HasOpenLine = false;
            }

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
                state.DisplayCache = null;
                state.Imported = false;
                state.Available &= IsActiveConnector(state.Trace);
                state.LastRecorded = null;
                state.HasOpenLine = false;
            }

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

                return new PerformanceSeries(state.Trace, state.Selected, state.Available, offset, state.Samples.Count, samples);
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
                while (!colors.Add(trace.Color))
                {
                    var sample = new SensorReading(trace.Identity, SensorUnits.For(trace.Identity.Metric), 0, _clock.GetUtcNow());
                    var definition = PerformanceTrace.Create(sample, trace.Source, colorIndex++)!;

                    trace = trace with { Color = definition.Color };
                }

                imported.Add(live.Trace.Key, new TraceState(trace)
                {
                    Available = true,
                    LastSeen = live.LastSeen,
                    StaleAfter = live.StaleAfter
                });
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

    private bool IsTraceEnabled(TraceState state) => state.Trace.IsForegroundFrameRate || _settings.GetValueOrDefault(state.Trace.Identity.PluginId)?.Enabled == true;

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
    }

    private sealed class TraceState(PerformanceTrace trace)
    {
        public PerformanceTrace Trace { get; set; } = trace;
        public bool Selected { get; set; }
        public bool Imported { get; set; }
        public bool Available { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public TimeSpan StaleAfter { get; set; }
        public DateTimeOffset? LastRecorded { get; set; }
        public bool HasOpenLine { get; set; }
        public List<PerformanceSample> Samples { get; } = [];
        public (int Count, double Start, double End, int Width, PerformanceSample[] Points)? DisplayCache { get; set; }
    }
}
