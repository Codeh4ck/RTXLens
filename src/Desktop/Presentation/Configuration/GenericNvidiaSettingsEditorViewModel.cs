using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Presentation.Infrastructure;

namespace RTXLens.Presentation.Configuration;

public sealed class GenericNvidiaSettingsEditorViewModel : EditableObject
{
    public sealed class AdditionalGpu(string id, string name, bool included) : EditableObject
    {
        public string Id => id;
        public string Name => name;
        public bool Included { get; set => Edit(ref field, value); } = included;
    }

    public sealed class TemperatureOverride(string deviceId, GpuTemperatureProfile profile, bool custom) : EditableObject
    {
        public string DeviceId => deviceId;
        public bool Custom { get; set => Edit(ref field, value); } = custom;
        public bool CoreWarningEnabled { get; set => Edit(ref field, value); } = profile.CoreC.HasValue;
        public bool MemoryWarningEnabled { get; set => Edit(ref field, value); } = profile.MemoryC.HasValue;
        public double CoreTemperatureWarningC { get; set => Edit(ref field, value); } = profile.CoreC ?? 81;
        public double MemoryTemperatureWarningC { get; set => Edit(ref field, value); } = profile.MemoryC ?? 85;
        public bool CustomNotifications { get; set => Edit(ref field, value); } = profile.Notifications is not null;
        public WarningPolicyEditorViewModel Policy { get; } = new();

        public GpuTemperatureProfile Build() => new(CoreWarningEnabled ? CoreTemperatureWarningC : null,
            MemoryWarningEnabled ? MemoryTemperatureWarningC : null, CustomNotifications ? Policy.Build() : null);
    }

    private readonly Dictionary<string, TemperatureOverride> _temperatures = [];
    public bool HasTemperatureOverrides => _temperatures.Values.Any(item => item.Custom);
    public GpuChoice[] TemperatureTargets { get; private set; } = [];

    private readonly HashSet<string> _additional;
    public ObservableCollection<AdditionalGpu> AdditionalGpus { get; } = [];
    public int PollingModeIndex { get; set => Edit(ref field, value); }

    private GpuChoice _selectedDevice;
    private bool _refreshing;
    private NvidiaDeviceInfo[] _devices = [];

    public ObservableCollection<GpuChoice> Devices { get; } = [];
    public double CoreTemperatureWarningC { get; set => Edit(ref field, value); }
    public double MemoryTemperatureWarningC { get; set => Edit(ref field, value); }
    public bool CoreWarningEnabled { get; set => Edit(ref field, value); }
    public bool MemoryWarningEnabled { get; set => Edit(ref field, value); }
    public int ElectricalSourceIndex { get; set => Edit(ref field, value); }

    [AllowNull]
    public GpuChoice SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!_refreshing && value is not null)
            {
                Edit(ref _selectedDevice, value);
            }
        }
    }

    public GenericNvidiaSettingsEditorViewModel(GenericNvidiaOptions options)
    {
        _additional = [.. options.AdditionalDeviceIds];
        _selectedDevice = new GpuChoice(options.DeviceId, options.DeviceId ?? "Automatic - first desktop GeForce RTX GPU");

        PollingModeIndex = (int)options.PollingMode;
        CoreTemperatureWarningC = options.CoreTemperatureWarningC ?? 81;
        MemoryTemperatureWarningC = options.MemoryTemperatureWarningC ?? 85;
        CoreWarningEnabled = options.CoreTemperatureWarningC is not null;
        MemoryWarningEnabled = options.MemoryTemperatureWarningC is not null;
        ElectricalSourceIndex = options.ElectricalSource switch { "WireView" => 1, "None" => 2, _ => 0 };

        foreach (var (id, profile) in options.TemperatureOverrides)
        {
            AddTemperature(id, profile, true);
        }

        SetDevices([]);
    }

    public TemperatureOverride TemperaturesFor(string id) => _temperatures.GetValueOrDefault(id) ??
                                                             AddTemperature(id, new(CoreWarningEnabled ? CoreTemperatureWarningC : null,
                                                                 MemoryWarningEnabled ? MemoryTemperatureWarningC : null), false);

    private TemperatureOverride AddTemperature(string id, GpuTemperatureProfile profile, bool custom)
    {
        var item = new TemperatureOverride(id, profile, custom);
        item.Policy.Load(profile.Notifications ?? new());

        item.Policy.Edited += NotifyEdited;
        item.Edited += NotifyEdited;

        _temperatures.Add(id, item);
        return item;
    }

    public void SetDevices(NvidiaDeviceInfo[] devices)
    {
        _devices = devices;

        var selectedId = _selectedDevice.Id;
        _refreshing = true;

        try
        {
            Devices.Clear();
            Devices.Add(new GpuChoice(null, "Automatic - first desktop GeForce RTX GPU"));

            foreach (var device in devices)
            {
                Devices.Add(new GpuChoice(device.DeviceId, device.HardwareName + " - " + device.DeviceId));
            }

            var selected = devices.FirstOrDefault(device => device.DeviceId == selectedId || device.LegacyDeviceId == selectedId)?.DeviceId ?? selectedId;
            if (selected is not null && Devices.All(device => device.Id != selected))
            {
                Devices.Add(new GpuChoice(selected, selected + " - currently unavailable"));
            }

            AdditionalGpus.Clear();

            foreach (var id in devices.Select(device => device.DeviceId).Union(_additional).ToArray())
            {
                var name = Devices.FirstOrDefault(choice => choice.Id == id)?.Name ?? id + " - currently unavailable";
                var item = new AdditionalGpu(id, name, _additional.Contains(id));

                item.Edited += () =>
                {
                    if (item.Included)
                    {
                        _additional.Add(id);
                    }
                    else
                    {
                        _additional.Remove(id);
                    }

                    NotifyEdited();
                };

                AdditionalGpus.Add(item);
            }

            var targets = devices.Select(device => device.DeviceId)
                .Union(_temperatures.Values.Where(item => item.Custom).Select(item => item.DeviceId))
                .Select(id => Devices.FirstOrDefault(device => device.Id == id) ?? new GpuChoice(id, id + " - currently unavailable"))
                .ToArray();

            if (!TemperatureTargets.SequenceEqual(targets))
            {
                TemperatureTargets = targets;
                Raise(nameof(TemperatureTargets));
            }

            _selectedDevice = Devices.First(device => device.Id == selected);
            Raise(nameof(SelectedDevice));
        }
        finally
        {
            _refreshing = false;
        }
    }

    public GenericNvidiaOptions Build()
    {
        var options = new GenericNvidiaOptions
        {
            DeviceId = SelectedDevice.Id,
            PollingMode = (GpuPollingMode)PollingModeIndex,
            AdditionalDeviceIds = [.. _additional],
            TemperatureOverrides = _temperatures.Values.Where(item => item.Custom).ToDictionary(item => item.DeviceId, item => item.Build()),
            CoreTemperatureWarningC = CoreWarningEnabled ? CoreTemperatureWarningC : null,
            MemoryTemperatureWarningC = MemoryWarningEnabled ? MemoryTemperatureWarningC : null,
            ElectricalSource = ElectricalSourceIndex switch { 0 => "Automatic", 1 => "WireView", 2 => "None", _ => throw new ArgumentException("Select an electrical source.") }
        };

        options.Validate();

        return options;
    }

    private bool MatchesTemperatures(GenericNvidiaOptions options)
    {
        try
        {
            return _temperatures.Values.Count(item => item.Custom) == options.TemperatureOverrides.Count
                   && options.TemperatureOverrides.All(pair => _temperatures.GetValueOrDefault(pair.Key) is { Custom: true } item
                                                               && item.Build() == pair.Value);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public bool Matches(GenericNvidiaOptions options) =>
        (SelectedDevice.Id == options.DeviceId || _devices.Any(device => device.DeviceId == SelectedDevice.Id && device.LegacyDeviceId == options.DeviceId))
        && MatchesTemperatures(options)
        && (int)options.PollingMode == PollingModeIndex && _additional.SetEquals(options.AdditionalDeviceIds)
        && (CoreWarningEnabled ? Math.Abs(CoreTemperatureWarningC - options.CoreTemperatureWarningC.GetValueOrDefault()) < 0.001 && options.CoreTemperatureWarningC.HasValue : options.CoreTemperatureWarningC is null)
        && (MemoryWarningEnabled ? Math.Abs(MemoryTemperatureWarningC - options.MemoryTemperatureWarningC.GetValueOrDefault()) < 0.001 && options.MemoryTemperatureWarningC.HasValue : options.MemoryTemperatureWarningC is null)
        && ElectricalSourceIndex == options.ElectricalSource switch { "WireView" => 1, "None" => 2, _ => 0 };
}
