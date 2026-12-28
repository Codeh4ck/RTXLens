using System.Buffers.Binary;
using RTXLens.Debugging.ViewModels;
using RTXLens.Hardware.Nvidia;
using RTXLens.Hardware.Nvidia.Diagnostics;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;

namespace RTXLens.Debugging.Processing;

internal sealed class SimulatedNvidiaHardwareSource(IEnumerable<DebugGpu> cards, TimeProvider clock) : INvidiaHardwareSource, INvidiaDiagnosticsReader
{
    public NvidiaDevice[] Discover() =>
    [
        .. cards
            .Where(card => card.Connected)
            .Select((card, index) => card.Device with { LegacyId = $"/gpu-nvidia/{index}" })
    ];

    private DebugGpu Find(string id) => cards.Single(card => card.Device.Id == id && card.Connected);

    public string ReadUuid(string deviceId) => Find(deviceId).HardwareId;

    public NvidiaSensor[] Read(NvidiaDevice device)
    {
        var card = Find(device.Id);

        if (card.ResetPending)
        {
            card.ResetPending = false;
            NvidiaDriverStatus.NvApi(-10);
        }

        if (card.Timeout)
        {
            throw new TimeoutException("GPU timed out");
        }

        var memory = device.IsAstral ? 32768 : 16384;
        var used = memory * (0.1f + (card.Usage * 0.006f));
        var duty = card.CoreC < 45 ? 0 : Math.Clamp(card.CoreC - 15, 30, 100);
        var idle = card.Usage < 5;

        return
        [
            new("GPU Hot Spot", SensorType.Temperature, 0, card.CoreC + 8),
            new("GPU Core Voltage", SensorType.Voltage, 0, 0.8f + (card.Usage * 0.0025f)),
            new("GPU Core", SensorType.Clock, 0, idle ? 315 : 2400 + (card.Usage * 4)),
            new("GPU Memory", SensorType.Clock, 0, idle ? 405 : 15001),
            new("GPU Memory Total", SensorType.SmallData, 0, memory),
            new("GPU Memory Used", SensorType.SmallData, 0, used),
            new("GPU Memory Free", SensorType.SmallData, 0, memory - used),
            new("GPU Memory", SensorType.Load, 0, used / memory * 100),
            new("GPU Fan 1", SensorType.Fan, 0, duty * 30),
            new("GPU Fan 1", SensorType.Control, 0, duty),
            new("GPU Fan 2", SensorType.Fan, 1, duty * 29),
            new("GPU Fan 2", SensorType.Control, 1, duty),
            new("GPU Board", SensorType.Power, 0, card.BoardWatts),
            new("GPU Core", SensorType.Temperature, 0, card.CoreC),
            new("GPU Memory Junction", SensorType.Temperature, 0, card.MemoryC),
            new("GPU Core", SensorType.Load, 0, card.Usage)
        ];
    }

    public NvidiaSensor[] ReadPins(NvidiaDevice device)
    {
        var card = Find(device.Id);
        if (!device.IsAstral || !card.PinsAvailable || card.Timeout)
        {
            return [];
        }

        Span<byte> frame = stackalloc byte[24];
        foreach (var pin in card.Pins)
        {
            var pair = frame[((6 - pin.Number) * 4)..];
            BinaryPrimitives.WriteUInt16BigEndian(pair, 12000);
            BinaryPrimitives.WriteUInt16BigEndian(pair[2..], (ushort)Math.Round(pin.Amps * 1000));
        }

        return AstralBoard.DecodePins(frame);
    }

    public NvidiaSensor[] ReadDomainClocks(NvidiaDevice device) =>
    [
        new("GPU Crossbar", SensorType.Clock, 0, 885 + (Find(device.Id).Usage * 10)),
        new("GPU System", SensorType.Clock, 0, 660 + (Find(device.Id).Usage * 10))
    ];

    public NvidiaDiagnostics Read(string deviceId)
    {
        var card = Find(deviceId);
        var idle = card.Usage < 5;
        var limits = card.PowerLimits;
        var reason = idle ? NvidiaClockReason.Idle
            : card.BoardWatts >= limits.EnforcedPowerLimitWatts ? NvidiaClockReason.SoftwarePowerCap : NvidiaClockReason.None;

        return new NvidiaDiagnostics(deviceId, clock.GetUtcNow(), (ulong)reason,
            (ulong)(NvidiaClockReason.Idle | NvidiaClockReason.SoftwarePowerCap), new(0, 0, 0, 0, 0),
            idle ? 8 : 0, [0, 1, 3, 5, 8],
            new(idle ? 1u : 5u, 5, 5, 16, 16, idle ? 2500u : 32000u, 32000,
                (uint)card.Usage * 256, (uint)card.Usage * 1024, 0, 0), limits);
    }

    public void Reset() { }
    public void Dispose() { }
}
