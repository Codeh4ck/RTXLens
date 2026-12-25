using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Discovery;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Hardware.Nvidia.Mapping;

namespace RTXLens.Hardware.Nvidia;

public sealed class NvidiaTelemetryReader(INvidiaHardwareSource source, TimeProvider clock) : IDisposable
{
    private readonly Lock _telemetryLock = new();
    private readonly Dictionary<string, DeviceState> _states = [];
    private readonly HashSet<string> _monitored = [];
    private readonly Selection _gpuSelection = new();
    private readonly Selection _pinSelection = new();
    private readonly Dictionary<string, DateTimeOffset> _retryAfter = [];

    private NvidiaDevice[] _devices = [];
    private DateTimeOffset _discoveredAt = DateTimeOffset.MinValue;
    private bool _disposed;
    private long _driverGeneration;
    private string? _primaryId;
    private bool _multiple;
    private bool _monitorAstrals;
    private Guid _session;
    private DateTimeOffset _sessionExpires;

    public long DriverGeneration => Interlocked.Read(ref _driverGeneration);

    private sealed class DeviceState(NvidiaDevice device)
    {
        public NvidiaDevice Device { get; } = device;
        public string? Uuid;
        public bool IdentityChecked;
        public NvidiaSample? Sample;
        public SensorReading[] Readings = [];
        public NvidiaSample? Pins;
        public bool AwaitingPins;
        public TimeSpan Freshness;
        public TimeSpan? PinFreshness;
        public string? Error;
        public string? PinError;
        public readonly NvidiaPollTimings GpuTimings = new();
        public readonly NvidiaPollTimings PinTimings = new();

        public void Identify(string? uuid)
        {
            if (Uuid is not null && Uuid != uuid)
            {
                Sample = null;
                Readings = [];
                Pins = null;
                PinError = Error = null;
            }

            Uuid = uuid;
            IdentityChecked = true;
        }
    }

    private DeviceState State(NvidiaDevice device)
    {
        if (!_states.TryGetValue(device.Id, out var state))
        {
            _states[device.Id] = state = new DeviceState(device);
        }

        return state;
    }

    private sealed class Selection
    {
        private string? _requested;

        public string? PciId { get; private set; }

        public void Forget() => PciId = null;

        public NvidiaDevice? Resolve(IEnumerable<NvidiaDevice> devices, string? requested)
        {
            if (_requested != requested)
            {
                _requested = requested;
                PciId = null;
            }

            var device = PciId is null
                ? devices.FirstOrDefault(item => requested is null || item.Id == requested || item.LegacyId == requested)
                : devices.FirstOrDefault(item => item.Id == PciId);

            PciId = device?.Id ?? PciId;
            return device;
        }
    }

    public void ClearGpu(bool forgetSelection = false)
    {
        using (_telemetryLock.EnterScope())
        {
            _monitored.Clear();
            _multiple = false;
            _states.Clear();

            if (forgetSelection)
            {
                _gpuSelection.Forget();
            }
        }
    }

    public void ClearPinSelection()
    {
        using (_telemetryLock.EnterScope())
        {
            _pinSelection.Forget();
            _monitorAstrals = false;
            foreach (var state in _states.Values)
            {
                state.AwaitingPins = false;
                state.Pins = null;
                state.PinError = null;
            }
        }
    }

    public NvidiaSample? ReadGpu(string? deviceId, TimeSpan staleAfter, INvidiaDiagnosticsReader? diagnostics, CancellationToken token,
        out SensorReading[] status, NvidiaPollTimings? timings = null)
        => ReadGpus(new GenericNvidiaOptions(deviceId), staleAfter, diagnostics, token, out status, timings);

    public NvidiaSample? ReadGpus(GenericNvidiaOptions options, TimeSpan staleAfter, INvidiaDiagnosticsReader? diagnostics,
        CancellationToken token, out SensorReading[] status, NvidiaPollTimings? timings = null,
        List<SensorReading>? additional = null)
    {
        using (_telemetryLock.EnterScope())
        {
            token.ThrowIfCancellationRequested();

            var devices = GetDevices();
            var primary = _gpuSelection.Resolve(devices, options.DeviceId);
            var identifying = clock.GetUtcNow() < _sessionExpires;

            _multiple = options.PollingMode != GpuPollingMode.Selected;
            if (options.PollingMode != GpuPollingMode.All)
            {
                _monitored.Clear();
            }

            _primaryId = _gpuSelection.PciId ?? options.DeviceId;
            if (_primaryId is not null)
            {
                _monitored.Add(_primaryId);
            }

            if (options.PollingMode == GpuPollingMode.Multiple)
            {
                _monitored.UnionWith(options.AdditionalDeviceIds);
            }

            foreach (var device in devices)
            {
                if (options.PollingMode == GpuPollingMode.All)
                {
                    _monitored.Add(device.Id);
                }

                if (identifying || _monitored.Contains(device.Id) || (_monitorAstrals && device.IsAstral))
                {
                    PollDevice(device, staleAfter, diagnostics, timings, token);
                }
            }

            if (additional is not null)
            {
                var now = clock.GetUtcNow();
                foreach (var device in devices)
                {
                    if (device != primary && (_monitored.Contains(device.Id) || (_monitorAstrals && device.IsAstral))
                        && _states.TryGetValue(device.Id, out var state) && state.Error is null
                        && state.Sample is { } sample && now - sample.ObservedAt <= state.Freshness)
                    {
                        additional.AddRange(state.Readings);
                    }
                }
            }

            status = [];
            if (primary is null || !_states.TryGetValue(primary.Id, out var selected))
            {
                return null;
            }

            status = selected.Readings;
            return selected.Sample;
        }
    }

    private bool CanPoll(NvidiaDevice device)
    {
        if (IsWaitingForDriver(device.Id))
        {
            return false;
        }

        if (_devices.Length == 0)
        {
            GetDevices();
        }

        return _devices.Any(current => current.Id == device.Id && current.SubsystemId == device.SubsystemId);
    }

    private void PollDevice(NvidiaDevice device, TimeSpan staleAfter, INvidiaDiagnosticsReader? diagnostics, NvidiaPollTimings? total, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (!CanPoll(device))
        {
            return;
        }

        var state = State(device);
        state.Sample = null;

        var timings = state.GpuTimings;
        timings.Clear();

        try
        {
            if (!state.IdentityChecked && (_multiple || state.Uuid is not null || clock.GetUtcNow() < _sessionExpires))
            {
                state.Identify(source.ReadUuid(device.Id));
            }

            NvidiaSensor[] sensors;
            using (timings.Measure("GPU readings"))
            {
                sensors = source.Read(device);
            }

            var sample = new NvidiaSample(device, clock.GetUtcNow(), sensors);
            NvidiaSensor[] clocks;

            using (timings.Measure("internal clocks"))
            {
                clocks = source.ReadDomainClocks(device);
            }

            var status = GenericNvidiaSnapshotMapper.Create(sample, new NvidiaSample(device, clock.GetUtcNow(), clocks));

            if (diagnostics is not null)
            {
                Plugins.GenericNvidia.Contracts.Devices.NvidiaDiagnostics? diagnostic;
                using (timings.Measure("NVML diagnostics"))
                {
                    diagnostic = diagnostics.Read(device.Id);
                }

                if (diagnostic is not null)
                {
                    status = [.. status, .. NvidiaDiagnosticsMapper.Create(diagnostic)];
                }
            }

            token.ThrowIfCancellationRequested();

            if (status.Any(reading => reading.Quality == Contracts.Enums.ReadingQuality.Valid))
            {
                if (state.Readings.Length > 0)
                {
                    var current = status.Select(reading => reading.Identity).ToHashSet();

                    status = [.. status, .. state.Readings.Where(reading => !current.Contains(reading.Identity))
                        .Select(reading => reading with { Quality = Contracts.Enums.ReadingQuality.Unavailable, Value = null })];
                }

                state.Readings = status;
            }
            else
            {
                state.Readings = [];
            }

            state.Sample = sample;
            state.Freshness = staleAfter;
            state.Error = state.Readings.Length == 0 ? "No readings" : null;
        }
        catch (NvidiaSessionLostException)
        {
            InvalidateSession(device.Id);
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            state.Readings = [];
            state.Error = error.Message;
        }
        finally
        {
            total?.Include(_multiple ? device.Id : "", timings);
        }
    }

    public NvidiaSample? ReadAstralPins(string? deviceId, CancellationToken token, out NvidiaSample? cachedGpu, NvidiaPollTimings? timings = null, TimeSpan? staleAfter = null,
        List<NvidiaSample>? additional = null)
    {
        using (_telemetryLock.EnterScope())
        {
            token.ThrowIfCancellationRequested();

            var devices = GetDevices();
            var primary = _pinSelection.Resolve(devices.Where(item => item.IsAstral), deviceId);

            cachedGpu = null;
            _monitorAstrals = additional is not null;

            foreach (var device in devices)
            {
                if (device.IsAstral && (device == primary || _monitorAstrals || (_multiple && _monitored.Contains(device.Id))))
                {
                    PollPins(device, timings, staleAfter, token);

                    if (additional is not null && device != primary && _states.TryGetValue(device.Id, out var other)
                        && other is { Pins: { Sensors.Length: > 0 } pins, PinError: null })
                    {
                        additional.Add(pins);
                    }
                }
            }

            if (primary is null || !_states.TryGetValue(primary.Id, out var state) || state.Pins is null)
            {
                return null;
            }

            if (_monitored.Contains(primary.Id) && state.Sample is { } gpu && clock.GetUtcNow() - gpu.ObservedAt <= state.Freshness)
            {
                cachedGpu = gpu;
            }

            return state.Pins;
        }
    }

    private void PollPins(NvidiaDevice device, NvidiaPollTimings? total, TimeSpan? staleAfter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (!CanPoll(device))
        {
            return;
        }

        var state = State(device);
        state.Pins = null;
        state.PinFreshness = staleAfter;
        state.PinTimings.Clear();

        try
        {
            NvidiaSensor[] pins;
            using (state.PinTimings.Measure("Astral pin reads"))
            {
                pins = source.ReadPins(device);
            }

            state.PinError = pins.Length == 0 ? "Pins unavailable" : null;
            if (!state.AwaitingPins || pins.Length > 0)
            {
                state.Pins = NvidiaSample.Create(device, clock.GetUtcNow(), pins);
                state.AwaitingPins = false;
            }
        }
        catch (NvidiaSessionLostException)
        {
            InvalidateSession(device.Id);
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            state.PinError = error.Message;
        }
        finally
        {
            total?.Include(_multiple ? device.Id : "", state.PinTimings);
        }
    }

    public IdentificationFrame Identification(IdentificationRequest request)
    {
        using (_telemetryLock.EnterScope())
        {
            var now = clock.GetUtcNow();
            if (request.Session is null && !request.Stop)
            {
                if (now < _sessionExpires)
                {
                    throw new ArgumentException("Another identification session is already running.");
                }

                _session = Guid.NewGuid();
            }
            else if (_session != request.Session || now >= _sessionExpires)
            {
                throw new ArgumentException("Identification expired. Start a new check.");
            }

            if (request.Stop)
            {
                _sessionExpires = default;
                return new(_session, []);
            }

            _sessionExpires = now.AddSeconds(5);

            var gpus = new List<IdentificationGpu>();
            foreach (var device in _devices)
            {
                if (!_states.TryGetValue(device.Id, out var state))
                {
                    continue;
                }

                // Pin polling can rediscover the card between GPU samples. Verify its UUID before reusing a fresh reading.
                if (!state.IdentityChecked && CheckIdentity(device) is null)
                {
                    continue;
                }

                if (state.Error is null && state.Sample is { } sample && now - sample.ObservedAt <= state.Freshness)
                {
                    gpus.Add(new(device.Id, state.Uuid, state.Readings));
                }
            }

            return new(_session, [.. gpus]);
        }
    }

    public GpuTelemetry[] GetTelemetry()
    {
        using (_telemetryLock.EnterScope())
        {
            var now = clock.GetUtcNow();

            var duplicates = _states.Values
                .Where(state => state.Uuid is not null)
                .GroupBy(state => state.Uuid)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet();

            return [.. _monitored.Select(Snapshot)];

            GpuTelemetry Snapshot(string id)
            {
                var primary = id == _primaryId;

                if (!_states.TryGetValue(id, out var state))
                {
                    return new(id, id, null, primary, "Disconnected", [], null, null, "", "");
                }

                var fresh = state.Sample is { } sample && now - sample.ObservedAt <= state.Freshness;
                var pins = state.Pins is { } frame && now - frame.ObservedAt <= (state.PinFreshness ?? state.Freshness) ? frame : null;
                var uuid = duplicates.Contains(state.Uuid) ? null : state.Uuid;

                return new(id, state.Device.Name, uuid, primary, state.Error ?? (fresh ? null : "Stale"), fresh ? state.Readings : [], pins,
                    state.PinError, state.GpuTimings.ToString(), state.PinTimings.ToString());
            }
        }
    }

    private bool IsWaitingForDriver(string deviceId)
    {
        if (!_retryAfter.TryGetValue(deviceId, out var retry))
        {
            return false;
        }

        if (clock.GetUtcNow() < retry)
        {
            return true;
        }

        _retryAfter.Remove(deviceId);
        return false;
    }

    private void InvalidateSession(string? deviceId)
    {
        Interlocked.Increment(ref _driverGeneration);

        if (deviceId is null)
        {
            _states.Clear();
        }
        else if (_states.TryGetValue(deviceId, out var state))
        {
            _states[deviceId] = new DeviceState(state.Device) { Error = "Driver reset · retrying", AwaitingPins = true };
        }

        _devices = [];

        if (deviceId is not null)
        {
            _retryAfter[deviceId] = clock.GetUtcNow() + TimeSpan.FromSeconds(5);
        }

        _discoveredAt = deviceId is null ? clock.GetUtcNow() : DateTimeOffset.MinValue;
        source.Reset();
    }

    public (NvidiaDevice Device, string? Uuid)[] GetInventory(CancellationToken token)
    {
        using (_telemetryLock.EnterScope())
        {
            var devices = GetDevices();
            var inventory = new List<(NvidiaDevice, string?)>(devices.Length);

            foreach (var device in devices)
            {
                token.ThrowIfCancellationRequested();

                inventory.Add((device, CheckIdentity(device)));
            }

            return [.. inventory];
        }
    }

    private string? CheckIdentity(NvidiaDevice device)
    {
        try
        {
            var uuid = CanPoll(device) ? source.ReadUuid(device.Id) : null;

            if (uuid is not null || _states.ContainsKey(device.Id))
            {
                State(device).Identify(uuid);
            }

            return uuid;
        }
        catch (NvidiaSessionLostException)
        {
            InvalidateSession(device.Id);
            return null;
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            return null;
        }
    }

    public NvidiaDevice[] GetDevices(bool refresh = false)
    {
        using (_telemetryLock.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            try
            {
                Discover(refresh);
                return [.. _devices];
            }
            catch (NvidiaSessionLostException)
            {
                InvalidateSession(null);
                return [];
            }
            catch
            {
                _states.Clear();
                _devices = [];
                _discoveredAt = DateTimeOffset.MinValue;

                source.Reset();

                throw;
            }
        }
    }

    private void Discover(bool refresh)
    {
        switch (refresh)
        {
            case false when clock.GetUtcNow() - _discoveredAt < TimeSpan.FromSeconds(5):
                return;
            case true:
                source.Reset();
                _states.Clear();
                break;
        }

        _devices = source.Discover();

        foreach (var (id, state) in _states.ToArray())
        {
            if (!_devices.Any(device => device.Id == id && device.Name == state.Device.Name && device.SubsystemId == state.Device.SubsystemId))
            {
                _states.Remove(id);
            }
            else
            {
                state.IdentityChecked = false;
            }
        }

        if (_devices.Length == 0)
        {
            source.Reset();
        }

        _discoveredAt = clock.GetUtcNow();
    }

    public void Dispose()
    {
        using (_telemetryLock.EnterScope())
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _devices = [];
            _states.Clear();
            _monitored.Clear();

            source.Dispose();
        }
    }
}
