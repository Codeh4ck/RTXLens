using System.Collections.ObjectModel;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging.Processing;
using RTXLens.Debugging.ViewModels;
using RTXLens.Hardware.Nvidia;
using RTXLens.Hardware.Nvidia.Mapping;
using RTXLens.Plugins.Asus.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Presentation.Infrastructure;

namespace RTXLens.Debugging;

public sealed class DebugGpuWorkstation : ObservableObject
{
    private sealed class SimulationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly SimulationClock _clock = new();
    private NvidiaTelemetryReader _reader;
    private int _nextSlot;
    private bool _refresh;
    private GenericNvidiaOptions _options = new();

    public ObservableCollection<DebugGpu> Cards { get; } = [];
    public GpuTelemetry[] Telemetry { get; private set; } = [];
    public event Action<bool>? Changed;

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
        _reader = CreateReader();
        AddDefaults();
    }

    private NvidiaTelemetryReader CreateReader() => new(new SimulatedNvidiaHardwareSource(Cards), _clock);

    internal void Reset()
    {
        Enabled = false;
        _reader.Dispose();
        _reader = CreateReader();
        Telemetry = [];
        Cards.Clear();
        AddDefaults();
    }

    private void AddDefaults()
    {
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

        Cards.Add(card);
        TopologyChanged();
    }

    public void Remove(DebugGpu card)
    {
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

    public void Select(DebugGpu card)
    {
        _options = _options with { DeviceId = card.Device.Id };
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

        var selected = _reader.ReadGpus(_options, freshness, null, CancellationToken.None, out _);

        _reader.ReadAstralPins(selected?.Device.Id ?? _options.DeviceId, CancellationToken.None, out _);
        Telemetry = _reader.GetTelemetry();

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
