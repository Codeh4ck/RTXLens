using RTXLens.Hardware.Nvidia;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Presentation.Infrastructure;

namespace RTXLens.Debugging.ViewModels;

public sealed class DebugGpu : EditableObject
{
    internal DebugGpu(int slot, bool astral)
    {
        Slot = slot;

        var model = astral ? "ROG Astral RTX 5090" : "Gigabyte RTX 5080";
        var board = astral ? "2b8510de/89e31043" : "2c0210de/00001458";

        Device = new NvidiaDevice($"debug-nvidia-pci/{slot + 128:x2}/00/{board}", $"/gpu-nvidia/{slot - 1}", model)
        {
            SubsystemId = astral ? 0x89E31043 : 0x00001458
        };

        WireView = new DebugWireView(Device.Id, this);
        PowerLimits = astral ? new(600, 600, 400, 600) : new(360, 360, 250, 400);
        HardwareId = $"GPU-00000000-0000-4000-8000-{slot:x12}";
        BoardWatts = slot switch { 1 => 452, 2 => 324, _ => 190 };
        CoreC = slot switch { 1 => 71, 2 => 62, _ => 51 };
        MemoryC = CoreC + 6;
        Usage = slot switch { 1 => 98, 2 => 78, _ => 43 };
        Pins = [.. Enumerable.Range(1, 6).Select(pin => new Pin(pin, ((BoardWatts - 20) / 72d) + ((pin - 3.5) * 0.02)))];

        foreach (var pin in Pins)
        {
            pin.Edited += NotifyEdited;
        }
    }

    public sealed class Pin(int number, double amps) : EditableObject
    {
        public int Number => number;
        public double Amps { get; set => Edit(ref field, value); } = Math.Round(amps, 2);
    }

    public int Slot { get; }
    public string Name => $"Virtual GPU {Slot} · {Device.Name}";
    public NvidiaDevice Device { get; }
    internal NvidiaPowerLimits PowerLimits { get; }
    public string HardwareId { get; }
    public Pin[] Pins { get; }
    public DebugWireView WireView { get; }
    public bool Connected { get; set => Edit(ref field, value); } = true;
    public bool Timeout { get; set => Edit(ref field, value); }
    public bool PinsAvailable { get; set => Edit(ref field, value); } = true;
    public int BoardWatts { get; set => Edit(ref field, value); }
    public int CoreC { get; set => Edit(ref field, value); }
    public int MemoryC { get; set => Edit(ref field, value); }
    public int Usage { get; set => Edit(ref field, value); }
    public bool Healthy { get; internal set => Set(ref field, value); }
    public bool Primary { get; internal set => Set(ref field, value); }
    public string Status { get; internal set => Set(ref field, value); } = "Waiting for simulation";
    internal bool ResetPending { get; set; }
}
