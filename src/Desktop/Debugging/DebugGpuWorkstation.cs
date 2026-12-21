using System.Collections.ObjectModel;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging.Processing;
using RTXLens.Debugging.ViewModels;
using RTXLens.Hardware.Nvidia;
using RTXLens.Hardware.Nvidia.Mapping;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Presentation.Infrastructure;

namespace RTXLens.Debugging;

public sealed class DebugGpuWorkstation : ObservableObject
{
    public sealed record LiveGpu(string DeviceId, string Name, bool Astral);

    private sealed class SimulationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly SimulationClock _clock = new();
    private readonly SimulatedNvidiaHardwareSource _source;

    private NvidiaTelemetryReader _reader;
    private int _nextSlot;
    private bool _refresh;
    private GenericNvidiaOptions _options = new();

    public ObservableCollection<DebugGpu> Cards { get; } = [];
    public GpuTelemetry[] Telemetry { get; private set; } = [];
    public LiveGpu? Live { get; private set => Set(ref field, value); }
    public DebugWireView? LiveWireView { get; private set => Set(ref field, value); }
    public bool LivePrimary { get; private set => Set(ref field, value); }
    public event Action<bool>? Changed;
    internal event Action<bool>? WireViewChanged;

    public bool IdentificationPsu { get; set => Set(ref field, value); }

    public bool Enabled
    {
        get;
        set
        {
            if (Set(ref field, value))
            {
                _refresh = true;
                Changed?.Invoke(true);
            }
        }
    }

    public DebugGpuWorkstation()
    {
        _source = new SimulatedNvidiaHardwareSource(Cards, _clock);
        _reader = CreateReader();

        AddDefaults();
    }

    private NvidiaTelemetryReader CreateReader() => new(_source, _clock);

    internal IEnumerable<(string Id, string Name, string LegacyId, bool Astral)> Devices()
    {
        if (Live is { } live)
        {
            yield return (live.DeviceId, $"Live · {live.Name}", live.DeviceId, live.Astral);
        }

        foreach (var card in Cards.Where(card => card.Connected))
        {
            yield return (card.Device.Id, card.Name, card.Device.LegacyId, card.Device.IsAstral);
        }
    }

    internal IEnumerable<DebugWireView> WireViews()
    {
        if (!Enabled)
        {
            yield break;
        }

        if (LiveWireView is { Editor.Enabled: true } installed && Live is not null)
        {
            yield return installed;
        }

        foreach (var card in Cards.Where(card => card is { Connected: true, WireView.Editor.Enabled: true }))
        {
            yield return card.WireView;
        }
    }

    public (string Id, string Name)? FindWireViewGpu(string deviceId)
    {
        var meter = WireViews().FirstOrDefault(item => item.Editor.DeviceId == deviceId);
        return meter is null ? null : (meter.GpuId, meter.Editor.Name);
    }

    private void WireViewEdited(bool structural)
    {
        if (Enabled)
        {
            WireViewChanged?.Invoke(structural);
        }
    }

    private void SetLiveWireView(string? id)
    {
        if (LiveWireView is { } previous)
        {
            previous.Editor.Edited -= WireViewEdited;
        }

        LiveWireView = id is null ? null : new DebugWireView(id);
        if (LiveWireView is { } meter)
        {
            meter.Editor.Edited += WireViewEdited;
        }
    }

    internal void UpdateLive(SensorSnapshot? snapshot)
    {
        var id = snapshot?.Sensors.FirstOrDefault(item => item.Identity.PluginId == NvidiaIdentity.Id)?.Identity.DeviceId
            ?? snapshot?.Sensors.FirstOrDefault(item => item.Identity.PluginId == AsusIdentity.Id)?.Identity.DeviceId;

        if (id is null)
        {
            Live = null;
            LivePrimary = false;
            return;
        }

        if (LiveWireView?.GpuId != id)
        {
            SetLiveWireView(id);
        }

        var astral = snapshot!.Sensors.Any(item => item.Identity.PluginId == AsusIdentity.Id && item.Identity.DeviceId == id);
        var name = snapshot.Plugins.FirstOrDefault(item => item.PluginId == NvidiaIdentity.Id)?.Message;
        var fallback = astral ? "ROG Astral" : "NVIDIA GPU";

        Live = new LiveGpu(id, string.IsNullOrWhiteSpace(name) ? fallback : name, astral);
        LivePrimary = _options.DeviceId == id;
    }

    public void SelectLive()
    {
        if (Live is { } live)
        {
            Select(live.DeviceId);
        }
    }

    internal void Reset()
    {
        Enabled = false;
        IdentificationPsu = false;

        _reader.Dispose();
        _reader = CreateReader();

        Telemetry = [];
        SetLiveWireView(Live?.DeviceId);

        foreach (var card in Cards)
        {
            card.WireView.Editor.Edited -= WireViewEdited;
        }

        Cards.Clear();
        AddDefaults();
    }

    private void AddDefaults()
    {
        LivePrimary = false;
        _nextSlot = 1;

        Add(true);
        Add(true);
        Add(false);

        _options = new(Cards[0].Device.Id) { PollingMode = GpuPollingMode.All };
    }

    public void Add(bool astral)
    {
        var card = new DebugGpu(_nextSlot++, astral);

        card.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(card.Connected))
            {
                _refresh = true;
            }
        };

        card.Edited += () =>
        {
            if (Enabled)
            {
                Changed?.Invoke(_refresh);
            }
        };

        card.WireView.Editor.Edited += WireViewEdited;
        Cards.Add(card);

        TopologyChanged();
    }

    public void Remove(DebugGpu card)
    {
        card.WireView.Editor.Edited -= WireViewEdited;
        Cards.Remove(card);

        TopologyChanged();
    }

    public void Reorder()
    {
        if (Cards.Count > 1)
        {
            Cards.Move(0, Cards.Count - 1);
            TopologyChanged();
        }
    }

    private void TopologyChanged()
    {
        _refresh = true;
        if (Enabled)
        {
            Changed?.Invoke(true);
        }
    }

    public void Select(DebugGpu card) => Select(card.Device.Id);

    private void Select(string deviceId)
    {
        Configure(_options with { DeviceId = deviceId, AdditionalDeviceIds = [.. _options.AdditionalDeviceIds.Where(id => id != deviceId)] });
        Changed?.Invoke(true);
    }

    public void ResetDriver(DebugGpu card)
    {
        card.ResetPending = true;
        Changed?.Invoke(false);
    }

    internal void Configure(GenericNvidiaOptions options)
    {
        options.Validate();
        _options = options;
        LivePrimary = Live is { } live && options.DeviceId == live.DeviceId;
    }

    internal GenericNvidiaOptions Selection(GenericNvidiaOptions original) => original with
    {
        DeviceId = _options.DeviceId,
        PollingMode = _options.PollingMode,
        AdditionalDeviceIds = _options.AdditionalDeviceIds
    };

    internal GpuTelemetry? Poll(DateTimeOffset now, TimeSpan freshness)
    {
        _clock.Now = now;
        if (_refresh)
        {
            _reader.GetDevices(refresh: true);
            _refresh = false;
        }

        var selected = _reader.ReadGpus(_options, freshness, _source, CancellationToken.None, out _);

        _reader.ReadAstralPins(selected?.Device.Id ?? _options.DeviceId, CancellationToken.None, out _);
        Telemetry = [.. _reader.GetTelemetry().Where(gpu => Cards.Any(card => card.Device.Id == gpu.DeviceId))];

        foreach (var card in Cards)
        {
            var gpu = Telemetry.FirstOrDefault(item => item.DeviceId == card.Device.Id);

            var status = !card.Connected
                ? "Disconnected" : gpu is null ? "Outside polling selection"
                : gpu.Error ?? $"{(gpu.ConnectorWatts.HasValue ? "Connector" : "Board")} power {gpu.DisplayWatts:0.0} W · {gpu.PinError ?? "Ready"}";

            card.Healthy = card.Connected && gpu is { Error: null, PinError: null };
            card.Primary = gpu?.Primary == true;
            card.Status = card.Primary ? "Primary · " + status : status;
        }

        return Telemetry.FirstOrDefault(gpu => gpu.Primary);
    }

    internal static List<SensorReading> AstralReadings(GpuTelemetry gpu)
    {
        var readings = new List<SensorReading>();
        if (gpu.Pins is not { } pins)
        {
            return readings;
        }

        readings.AddRange(from sensor in pins.Sensors.Where(sensor => sensor.Name.StartsWith("12VHPWR Pin ", StringComparison.Ordinal))
            let metric = sensor.Type switch
            {
                SensorType.Current => SensorMetric.Current,
                SensorType.Voltage => SensorMetric.Voltage,
                SensorType.Power => SensorMetric.Power,
                _ => throw new InvalidOperationException("Unexpected pin sensor.")
            }
            select new SensorReading(new SensorIdentity(AsusIdentity.Id, gpu.DeviceId, SensorComponent.GpuPin, metric, sensor.Index), SensorUnits.For(metric), sensor.Value, pins.ObservedAt));

        readings.AddRange(GenericNvidiaSnapshotMapper.Create(pins).Select(reading => reading with { Identity = reading.Identity with { PluginId = AsusIdentity.Id } }));

        return readings;
    }
}
