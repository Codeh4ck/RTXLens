using System.Buffers.Binary;
using RTXLens.Debugging.ViewModels;
using RTXLens.Hardware.Nvidia;

namespace RTXLens.Debugging.Processing;

internal sealed class SimulatedNvidiaHardwareSource(IEnumerable<DebugGpu> cards) : INvidiaHardwareSource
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

        return
        [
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

    public NvidiaSensor[] ReadDomainClocks(NvidiaDevice device) => [];
    public void Reset() { }
    public void Dispose() { }
}
