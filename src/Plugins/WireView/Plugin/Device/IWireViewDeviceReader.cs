using RTXLens.Plugins.WireView.Contracts.Common;

namespace RTXLens.Plugins.WireView.Device;

public sealed record IdentifiedConfig(string HardwareId, DeviceConfig Config);

public interface IWireViewDisplayGuard
{
    void CheckSettingsAccess(IWireViewDeviceReader reader);
}

public interface IWireViewDeviceReader : IDisposable
{
    string PortName { get; }
    IWireViewDeviceReader? FindDevice(string deviceId);
    WireViewSensorData? TryReadSensors(CancellationToken cancellationToken);
    IEnumerable<(string Port, WireViewSensorData Data)> ReadAdditional(CancellationToken token) => [];
    DeviceConfig? ReadConfig();
    IdentifiedConfig? ReadIdentifiedConfig() => null;
    DeviceConfig PreviewDisplay(DeviceConfig changes) => throw new NotSupportedException("Temporary display changes are unavailable.");
    DeviceConfig ApplyConfig(DeviceConfig changes) => throw new NotSupportedException("This WireView reader does not support configuration writes.");
    byte[]? ReadConfigRaw();
    bool ClearIdentifiedFaults(string hardwareId);
    bool ClearFaults(ushort faultStatusMask, ushort faultLogMask);
    void Reset();
}
