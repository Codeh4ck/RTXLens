using RTXLens.Plugins.WireView.Contracts;
using RTXLens.Plugins.WireView.Contracts.Common;
using System.IO.Ports;
using System.Text;
using System.Security.Cryptography;
using RTXLens.Core.Configuration;
// ReSharper disable InconsistentNaming

namespace RTXLens.Plugins.WireView.Device;

// ReSharper disable once ContextualLoggerProblem
public sealed class WireViewProReader : IWireViewDeviceReader
{
    private const int Baud = 115200;
    private const int ProSensorSize = 100;
    private const int CompactSensorSize = 96;
    private const int FanSensorSize = 104;
    private const string ProWelcome = "Thermal Grizzly WireView Pro II";
    private const string PhanteksWelcome = "Thermal Grizzly WireView II";

    private const int ReadTimeoutMs = 500;
    private const int LockTimeoutMs = 1000;

    private const int OffTs = 0;
    private const int OffReadings = 12;
    private const int OffTotalPower = 84;
    private const int OffTotalCurrent = 88;
    private const int OffAverageVoltage = 92;
    private const int OffHpwrCap = 94;
    private const int OffFaultStatus = 96;
    private const int OffFaultLog = 98;

    private const int PsVoltage = 0;
    private const int PsCurrent = 4;
    private const int PsSize = 12;


    private const byte CmdReadVendorData = 0x01;
    private const byte CmdReadUid = 0x02;
    private const byte CmdReadSensors = 0x04;
    private const byte CmdReadConfig = 0x05;
    private const byte CmdWriteConfig = 0x06;
    private const byte CmdNvmConfig = 0xF2;
    private const byte NvmLoad = 1;
    private const byte NvmStore = 2;

    // Product IDs from ElmorLabs WireViewDeviceLib, all under protocol vendor 0xEF.
    private enum DeviceProduct : byte
    {
        Unknown = 0,
        ProII = 0x05,
        ProIINoctua = 0x06,
        Phanteks = 0x08
    }

    private readonly object _portMonitor = new();
    private readonly ILogger<WireViewPlugin> _logger;
    private readonly Func<List<string>> _discover;
    private readonly Func<string, IWireViewPort> _createPort;
    private readonly Dictionary<string, WireViewProReader> _additional = new(StringComparer.OrdinalIgnoreCase);

    private IWireViewPort? _port;

    public WireViewProReader(ILogger<WireViewPlugin> logger)
        : this(logger, Stm32PortFinder.FindMatchingComPorts, name =>
            new SharedSerialPort(name, Baud, Parity.None, 8, StopBits.One) { ReadTimeout = ReadTimeoutMs, WriteTimeout = ReadTimeoutMs }) { }

    internal WireViewProReader(ILogger<WireViewPlugin> logger, Func<List<string>> discover, Func<string, IWireViewPort> createPort)
    {
        _logger = logger;
        _discover = discover;
        _createPort = createPort;
    }

    private bool _handshakeComplete;
    private byte _firmwareVersion;
    private DeviceProduct _product;
    private int _sensorSize;

    private bool UsesProProtocol => _product is DeviceProduct.ProII or DeviceProduct.ProIINoctua;
    public string PortName { get; private set; } = string.Empty;

    public WireViewSensorData? TryReadSensors(CancellationToken token) => ReadAvailableSensors(token);

    private long _nextDiscovery;
    private string? _primary;

    public IWireViewDeviceReader? FindDevice(string deviceId)
    {
        if (PortName.Equals(deviceId, StringComparison.OrdinalIgnoreCase))
        {
            return _handshakeComplete ? this : null;
        }

        return _additional.TryGetValue(deviceId, out var reader) && reader._handshakeComplete ? reader : null;
    }

    public IEnumerable<(string Port, WireViewSensorData Data)> ReadAdditional(CancellationToken token)
    {
        var discover = _primary != PortName || Environment.TickCount64 >= _nextDiscovery;
        if (discover)
        {
            _primary = PortName;
            _nextDiscovery = Environment.TickCount64 + 3000;

            var ports = FindComPorts().ToHashSet(StringComparer.OrdinalIgnoreCase);
            ports.Remove(PortName);

            foreach (var removed in _additional.Keys.Where(port => !ports.Contains(port)).ToArray())
            {
                _additional[removed].Dispose();
                _additional.Remove(removed);
            }

            foreach (var port in ports.Where(port => !_additional.ContainsKey(port)))
            {
                _additional.Add(port, new WireViewProReader(_logger, () => [port], _createPort));
            }
        }

        foreach (var (port, reader) in _additional)
        {
            token.ThrowIfCancellationRequested();

            if ((discover || reader._handshakeComplete) && reader.TryReadPort(port) is { } data)
            {
                yield return (port, data);
            }
        }
    }

    public void Dispose() => Reset();

    public void Reset()
    {
        DisposePort();

        foreach (var reader in _additional.Values)
        {
            reader.DisposePort();
        }

        _additional.Clear();
        _primary = null;
    }

    private void DisposePort()
    {
        lock (_portMonitor)
        {
            try
            {
                _port?.Dispose();
            }
            catch
            {
                // ignored
            }

            _port = null;
            PortName = string.Empty;
            _handshakeComplete = false;
            _product = DeviceProduct.Unknown;
            _sensorSize = 0;
        }
    }

    private WireViewSensorData? ReadAvailableSensors(CancellationToken token)
    {
        lock (_portMonitor)
        {
            if (token.IsCancellationRequested)
            {
                return null;
            }

            if (_port is not null && TryReadPort(PortName) is { } current)
            {
                return current;
            }

            if (!token.IsCancellationRequested)
            {
                foreach (var candidate in FindComPorts())
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    if (TryReadPort(candidate) is { } data)
                    {
                        return data;
                    }
                }
            }
            return null;
        }
    }

    private WireViewSensorData? TryReadPort(string portName)
    {
        try
        {
            if (_port is null)
            {
                PortName = portName;
                _port = _createPort(portName);
            }

            if (ReadSensors(_port) is { } data)
            {
                return data;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error probing or reading WireView on {Port}", portName);
        }

        DisposePort();

        return null;
    }

    private WireViewSensorData? ReadSensors(IWireViewPort port)
    {
        try
        {
            if (!port.Open())
            {
                _logger.LogDebug("Could not open WireView candidate {Port}", PortName);
                return null;
            }

            if (!_handshakeComplete && !Handshake(port))
            {
                return null;
            }

            port.DiscardInBuffer();
            port.Write([CmdReadSensors], 0, 1);

            var buffer = ReadSensorFrame(port);

            if (buffer is null)
            {
                _logger.LogDebug("Incomplete WireView sensor response on {Port}", PortName);
                return null;
            }

            return Parse(buffer);
        }
        finally
        {
            port.Close();
        }
    }

    private byte[]? ReadSensorFrame(IWireViewPort port)
    {
        if (UsesProProtocol)
        {
            return ReadExact(port, ProSensorSize);
        }

        if (_sensorSize > 0)
        {
            var frame = ReadExact(port, _sensorSize);
            return port.BytesToRead == 0 ? frame : null;
        }

        // Phanteks firmware can send either the compact or fan-field layout
        // Measure the first complete reply before selecting the offsets for later polls
        var buffer = new byte[FanSensorSize + 1];
        var length = ReadInto(port, buffer, 0);

        if (length is not (CompactSensorSize or FanSensorSize))
        {
            return null;
        }

        _sensorSize = length;
        return buffer[..length];
    }

    public bool ClearIdentifiedFaults(string hardwareId) => ClearFaults(0, 0, hardwareId);

    public bool ClearFaults(ushort faultStatusMask = 0xFFFF, ushort faultLogMask = 0xFFFF) =>
        ClearFaults(faultStatusMask, faultLogMask, null);

    private bool ClearFaults(ushort faultStatusMask, ushort faultLogMask, string? expectedHardwareId)
    {
        if (_port is null)
        {
            _logger.LogWarning("Cannot clear faults - no port available");
            return false;
        }

        if (!Monitor.TryEnter(_portMonitor, LockTimeoutMs))
        {
            _logger.LogWarning("Could not acquire port lock on {Port}, skipping fault clear", PortName);
            return false;
        }

        try
        {
            if (_port is null || !_port.Open())
            {
                return false;
            }

            if (!Handshake(_port))
            {
                return false;
            }

            if (expectedHardwareId is not null && (!UsesProProtocol || ReadUid(_port) is not { } uid || HardwareId(uid) != expectedHardwareId))
            {
                return false;
            }

            _port.DiscardInBuffer();

            _port.Write([
                14,
                (byte)(faultStatusMask & byte.MaxValue),
                (byte)((faultStatusMask >> 8) & byte.MaxValue),
                (byte)(faultLogMask & byte.MaxValue),
                (byte)((faultLogMask >> 8) & byte.MaxValue)
            ], 0, 5);

            _port.Close();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear faults on {Port}", PortName);
            return false;
        }
        finally
        {
            _port?.Close();
            Monitor.Exit(_portMonitor);
        }
    }

    public DeviceConfig? ReadConfig() => WithConfigPort((port, payload) =>
        ParseConfig(payload, payload[2]) with { EditToken = ReadEditToken(port, payload), FirmwareVersion = _firmwareVersion });

    public IdentifiedConfig? ReadIdentifiedConfig() => WithConfigPort<IdentifiedConfig>((port, payload) =>
    {
        var uid = ReadUid(port) ?? throw new ArgumentException("Cannot verify the WireView identity.");
        var config = ParseConfig(payload, payload[2]) with
        {
            FirmwareVersion = _firmwareVersion,
            EditToken = ReadEditToken(port, payload, uid)
        };

        return new(HardwareId(uid), config);
    });

    private static string HardwareId(byte[] uid) => $"wireview/{Convert.ToHexString(SHA256.HashData(uid))}";

    public byte[]? ReadConfigRaw() => WithConfigPort((_, payload) => payload);

    public DeviceConfig ApplyConfig(DeviceConfig changes) => ApplyConfig(changes, persist: true);

    public DeviceConfig PreviewDisplay(DeviceConfig changes) => ApplyConfig(changes, persist: false);

    private DeviceConfig ApplyConfig(DeviceConfig changes, bool persist) => WithConfigPort((port, original) =>
    {
        var token = ReadEditToken(port, original);
        if (token is null)
        {
            throw new ArgumentException("This WireView firmware did not provide a complete, editable configuration.");
        }

        if (!string.Equals(token, changes.EditToken, StringComparison.Ordinal))
        {
            throw new ConfigurationConflictException();
        }

        if (!persist)
        {
            changes = ParseConfig(original, original[2]) with { Display = changes.Display };
        }

        var desired = WireViewConfigCodec.Patch(original, changes, _firmwareVersion);
        if (!persist)
        {
            original.AsSpan(0, original[2] == 0 ? 64 : original[2] == 1 ? 65 : 68).CopyTo(desired);
        }

        if (desired.AsSpan().SequenceEqual(original))
        {
            return ParseConfig(original, original[2]) with { EditToken = token, FirmwareVersion = _firmwareVersion };
        }

        var saved = WriteAndVerifyConfig(desired, frame => port.Write(frame, 0, frame.Length),
            () => ReadConfigPayload(port), Thread.Sleep, persist);

        return ParseConfig(saved, saved[2]) with { EditToken = ReadEditToken(port, saved), FirmwareVersion = _firmwareVersion };
    }) ?? throw new IOException("Could not read WireView settings before applying changes.");

    private T? WithConfigPort<T>(Func<IWireViewPort, byte[], T> operation) where T : class
    {
        if (!Monitor.TryEnter(_portMonitor, LockTimeoutMs))
        {
            return null;
        }

        try
        {
            if (_port is not { } port || !port.Open() || !Handshake(port))
            {
                return null;
            }

            if (!UsesProProtocol)
            {
                throw new ArgumentException("Device settings are available for WireView Pro II models.");
            }

            var payload = ReadConfigPayload(port);
            return payload is null ? null : operation(port, payload);
        }
        finally
        {
            _port?.Close();
            Monitor.Exit(_portMonitor);
        }
    }

    private static byte[]? ReadConfigPayload(IWireViewPort port)
    {
        port.DiscardInBuffer();
        port.Write([CmdReadConfig], 0, 1);

        var header = ReadExact(port, 4);
        if (header is null)
        {
            return null;
        }

        var size = WireViewConfigCodec.Size(header[2]);
        if (size == 0)
        {
            return null;
        }

        var payload = new byte[size];
        header.CopyTo(payload, 0);

        var length = 4 + ReadInto(port, payload, 4);

        if (port.BytesToRead > 0)
        {
            return null;
        }

        if (length == size)
        {
            return payload;
        }

        // Keep the original read-only layouts. A truncated write layout is never editable.
        var legacySize = header[2] switch { 0 => 64, 1 => 72, 2 => 88, _ => 0 };
        return length == legacySize ? payload[..length] : null;
    }

    private string? ReadEditToken(IWireViewPort port, byte[] payload, byte[]? uid = null)
    {
        if (_firmwareVersion < WireViewSettingsValidation.MinimumWritableFirmware || payload.Length != WireViewConfigCodec.Size(payload[2]))
        {
            return null;
        }

        uid ??= ReadUid(port);
        return uid is null ? null : Convert.ToHexString(SHA256.HashData([_firmwareVersion, .. uid, .. payload.AsSpan(2)]));
    }

    private static byte[]? ReadUid(IWireViewPort port)
    {
        port.DiscardInBuffer();
        port.Write([CmdReadUid], 0, 1);

        var uid = ReadExact(port, 12);
        return uid is null || uid.All(value => value == 0) || uid.All(value => value == byte.MaxValue) ? null : uid;
    }

    internal static byte[] WriteAndVerifyConfig(byte[] desired, Action<byte[]> send, Func<byte[]?> read, Action<int> delay, bool persist = true)
    {
        foreach (var frame in ConfigWriteFrames(desired))
        {
            send(frame);
        }

        var verified = ReadBack(desired, read, delay);
        if (!persist)
        {
            return verified;
        }

        send(NvmFrame(NvmStore));
        delay(250);

        send(NvmFrame(NvmLoad));
        return ReadBack(desired, read, delay);
    }

    private static IEnumerable<byte[]> ConfigWriteFrames(byte[] payload)
    {
        const int chunkSize = 62;
        for (var offset = 0; offset < payload.Length; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, payload.Length - offset);
            var frame = new byte[count + 2];

            frame[0] = CmdWriteConfig;
            frame[1] = (byte)offset;

            payload.AsSpan(offset, count).CopyTo(frame.AsSpan(2));

            yield return frame;
        }
    }

    private static byte[] NvmFrame(byte command) => [CmdNvmConfig, 0x55, 0xAA, 0x55, 0xAA, command];

    private static byte[] ReadBack(byte[] expected, Func<byte[]?> read, Action<int> delay)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            delay(75);

            var actual = read();
            if (actual?.Length == expected.Length && actual.AsSpan(2).SequenceEqual(expected.AsSpan(2)))
            {
                return actual;
            }
        }

        throw new IOException("WireView did not return the expected settings. Refresh before trying again.");
    }

    internal (string Port, string Model, string? HardwareId, bool SupportsSettings)[] DiscoverDevices(CancellationToken token)
    {
        var devices = new List<(string, string, string?, bool)>();

        foreach (var name in _discover())
        {
            token.ThrowIfCancellationRequested();

            try
            {
                using var port = _createPort(name);
                if (!port.Open() || Identify(port) is not { } identity)
                {
                    continue;
                }

                var uid = ReadUid(port);
                var id = uid is null ? null : HardwareId(uid);

                devices.Add((name.ToLowerInvariant(), identity.Model, id, identity.Product != DeviceProduct.Phanteks));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException)
            {
                _logger.LogDebug(error, "Could not identify WireView on {Port}", name);
            }
        }

        return [.. devices];
    }

    private bool Handshake(IWireViewPort port)
    {
        _handshakeComplete = false;
        if (Identify(port) is not { } identity)
        {
            return false;
        }

        if (identity.Product != _product)
        {
            _product = identity.Product;
            _sensorSize = 0;
        }

        _firmwareVersion = identity.Firmware;

        _logger.LogInformation("Identified {Model} on {Port}, firmware {FirmwareVersion}", identity.Model, port.PortName, identity.Firmware);
        _handshakeComplete = true;

        return true;
    }

    private (DeviceProduct Product, string Model, byte Firmware)? Identify(IWireViewPort port)
    {
        port.DiscardInBuffer();
        string? welcome;

        try
        {
            port.RtsEnable = true;
            port.Write([], 0, 0);
            welcome = ReadWelcome(port);
        }
        finally
        {
            port.RtsEnable = false;
        }

        if (welcome is null)
        {
            _logger.LogDebug("No recognized WireView welcome response on {Port}", port.PortName);
            return null;
        }

        port.DiscardInBuffer();
        port.Write([CmdReadVendorData], 0, 1);

        var vendorData = ReadExact(port, 3);
        if (vendorData is null)
        {
            _logger.LogDebug("Incomplete WireView vendor response on {Port}", port.PortName);
            return null;
        }

        var product = vendorData[0] == 0xEF ? (DeviceProduct)vendorData[1] : DeviceProduct.Unknown;
        var model = (welcome, product) switch
        {
            (ProWelcome, DeviceProduct.ProII) => WireViewIdentity.PluginName,
            (ProWelcome, DeviceProduct.ProIINoctua) => "WireView Pro II Noctua Edition",
            (PhanteksWelcome, DeviceProduct.Phanteks) => "WireView II Phanteks Edition",
            _ => null
        };

        if (model is null)
        {
            _logger.LogDebug("Unsupported WireView device on {Port}: vendor {VendorId:X2}, product {ProductId:X2}",
                port.PortName, vendorData[0], vendorData[1]);
            return null;
        }

        return (product, model, vendorData[2]);
    }

    private static string? ReadWelcome(IWireViewPort port)
    {
        var prefix = ReadExact(port, PhanteksWelcome.Length + 1);
        if (prefix is null)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(prefix);
        if (text == PhanteksWelcome + '\0')
        {
            return PhanteksWelcome;
        }

        if (!ProWelcome.StartsWith(text, StringComparison.Ordinal))
        {
            return null;
        }

        var suffix = ReadExact(port, ProWelcome.Length + 1 - prefix.Length);
        return suffix is not null && text + Encoding.ASCII.GetString(suffix) == ProWelcome + '\0' ? ProWelcome : null;
    }

    private static byte[]? ReadExact(IWireViewPort port, int size)
    {
        var buffer = new byte[size];
        return ReadInto(port, buffer, 0) == size ? buffer : null;
    }

    private static int ReadInto(IWireViewPort port, byte[] buffer, int startOffset)
    {
        var offset = startOffset;
        var start = Environment.TickCount;

        while (offset < buffer.Length && Environment.TickCount - start < ReadTimeoutMs)
        {
            if (port.BytesToRead > 0)
            {
                offset += port.Read(buffer, offset, buffer.Length - offset);
            }
            else
            {
                Thread.Sleep(1); // yield CPU instead of spinning
            }
        }

        return offset - startOffset;
    }

    internal static WireViewSensorData Parse(byte[] b)
    {
        var tempIn = ReadI16(b, OffTs + 0) / 10.0;
        var tempOut = ReadI16(b, OffTs + 2) / 10.0;
        var pro = b.Length == ProSensorSize;
        var extTemp1 = pro ? ReadI16(b, OffTs + 4) / 10.0 : -100;
        var extTemp2 = pro ? ReadI16(b, OffTs + 6) / 10.0 : -100;

        // Both Phanteks layouts shift the six power readings and the totals by the same amount.
        var shift = b.Length - ProSensorSize;

        var voltage = new double[6];
        var current = new double[6];
        var power = new double[6];

        for (var i = 0; i < 6; i++)
        {
            var @base = OffReadings + shift + (i * PsSize);
            voltage[i] = ReadI16(b, @base + PsVoltage) / 1000.0; // mV → V
            current[i] = ReadU32(b, @base + PsCurrent) / 1000.0; // mA → A
            power[i] = voltage[i] * current[i];
        }

        var psuCapW = b[OffHpwrCap + shift] switch { 0 => 600, 1 => 450, 2 => 300, 3 => 150, _ => 0 };

        return new WireViewSensorData(
            voltage, current, power,
            tempIn, tempOut, extTemp1, extTemp2,
            psuCapW,
            ReadU16(b, OffFaultStatus + shift),
            ReadU16(b, OffFaultLog + shift))
        {
            ReportedAverageVoltageV = ReadU16(b, OffAverageVoltage + shift) / 1000.0,
            ReportedTotalPowerW = ReadU32(b, OffTotalPower + shift) / 1000.0,
            ReportedTotalCurrentA = ReadU32(b, OffTotalCurrent + shift) / 1000.0
        };
    }

    internal static DeviceConfig ParseConfig(byte[] b, int version)
    {
        var friendlyName = Encoding.ASCII.GetString(b, 3, 32).TrimEnd('\0');

        // 1 byte padding at [35] for FanConfig alignment
        var fanMode = b[36];
        var tempSource = b[37];
        var dutyMin = b[38];
        var dutyMax = b[39];
        var fanTempMin = ReadI16(b, 40) / 10.0;
        var fanTempMax = ReadI16(b, 42) / 10.0;

        var backlightDuty = b[44];
        // 1 byte padding at [45] for ushort alignment

        var faultDisplayEnable = ReadU16(b, 46);
        var faultBuzzerEnable = ReadU16(b, 48);
        var faultSoftPowerEnable = ReadU16(b, 50);
        var faultHardPowerEnable = ReadU16(b, 52);
        var tsFaultThreshold = ReadI16(b, 54) / 10.0;
        var ocpFaultThreshold = b[56];
        var wireOcpFaultThreshold = b[57];
        var oppFaultThreshold = ReadU16(b, 58);
        var currentImbalanceThreshold = b[60];
        var currentImbalanceMinLoad = b[61];
        var shutdownWaitTime = b[62];
        var loggingInterval = b[63];

        var averaging = version >= 1 && b[64] < DeviceConfig.AveragingOptions.Count
            ? DeviceConfig.AveragingOptions[b[64]] : null;

        return new DeviceConfig
        {
            Version = version,
            Display = WireViewConfigCodec.ReadDisplay(b, version),
            FriendlyName = friendlyName,
            BacklightDuty = backlightDuty,
            LoggingInterval = loggingInterval,
            Averaging = averaging,
            FanMode = fanMode == 0 ? "Curve" : "Fixed",
            FanTempSource = tempSource switch
            {
                0 => "TsIn", 1 => "TsOut", 2 => "Ts1", 3 => "Ts2", 4 => "Tmax", _ => "Unknown"
            },
            FanDutyMin = dutyMin,
            FanDutyMax = dutyMax,
            FanTempMinC = fanTempMin,
            FanTempMaxC = fanTempMax,
            TsFaultThresholdC = tsFaultThreshold,
            OcpFaultThresholdA = ocpFaultThreshold,
            WireOcpFaultThresholdA = wireOcpFaultThreshold / 10.0,
            OppFaultThresholdW = oppFaultThreshold,
            CurrentImbalanceThreshold = currentImbalanceThreshold,
            CurrentImbalanceMinLoad = currentImbalanceMinLoad,
            ShutdownWaitTimeS = shutdownWaitTime,
            FaultDisplayEnable = faultDisplayEnable,
            FaultBuzzerEnable = faultBuzzerEnable,
            FaultSoftPowerEnable = faultSoftPowerEnable,
            FaultHardPowerEnable = faultHardPowerEnable
        };
    }

    private static short ReadI16(byte[] b, int o) => (short)(b[o] | (b[o + 1] << 8));
    private static ushort ReadU16(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
    private static uint ReadU32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

    private List<string> FindComPorts()
    {
        try
        {
            var ports = _discover();
            if (ports.Count == 0)
            {
                _logger.LogDebug("No matching WireView COM ports found");
            }

            return ports;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate COM ports");
            return [];
        }
    }
}
