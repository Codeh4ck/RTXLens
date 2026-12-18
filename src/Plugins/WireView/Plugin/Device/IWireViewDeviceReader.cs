using RTXLens.Plugins.WireView.Contracts.Common;

namespace RTXLens.Plugins.WireView.Device;

public interface IWireViewDeviceReader : IDisposable
{
    string PortName { get; }
    IWireViewDeviceReader? FindDevice(string deviceId);
    WireViewSensorData? TryReadSensors(CancellationToken cancellationToken);
    IEnumerable<(string Port, WireViewSensorData Data)> ReadAdditional(CancellationToken token) => [];
    DeviceConfig? ReadConfig();
    DeviceConfig ApplyConfig(DeviceConfig changes) => throw new NotSupportedException("This WireView reader does not support configuration writes.");
    byte[]? ReadConfigRaw();
    bool ClearFaults(ushort faultStatusMask, ushort faultLogMask);
    void Reset();
}
