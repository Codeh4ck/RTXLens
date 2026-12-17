using System.Security.Cryptography;
using System.Text;
using HidSharp;
using Microsoft.Extensions.Logging;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Plugins.Msi.Contracts.Telemetry;
using RTXLens.Plugins.Msi.Control;
using RTXLens.Plugins.Msi.Protocol;

namespace RTXLens.Plugins.Msi.Device;

public sealed class MsiPsuReader(ILogger<MsiPsuReader> logger) : IMsiPsuReader
{
    internal sealed record Device(string Path, int ProductId, Func<IMsiPsuTransport> Open);

    private readonly MsiFanControlSession _fan = new(logger);
    private readonly Func<string?, Device?> _select = SelectDevice;
    private IMsiPsuTransport? _transport;
    private MsiPowerNotifications? _power;
    private int _powerVersion;
    private string? _deviceId;
    private string _model = "";
    private string _revision = "";

    internal MsiPsuReader(ILogger<MsiPsuReader> logger, MsiPowerNotifications power, Func<string?, Device?> select) : this(logger)
    {
        _power = power;
        _select = select;
    }

    internal MsiPsuIdentity Identity { get; init; } = new();

    public MsiDeviceInfo[] Devices => DiscoverDevices();

    internal static MsiDeviceInfo[] DiscoverDevices() => OperatingSystem.IsWindows() ? [.. SupportedDevices().Select(Describe)] : [];

    private static MsiDeviceInfo Describe(HidDevice device) => new(device.DevicePath, "MSI " + MsiPsuModels.Name(device.VendorID, device.ProductID));

    internal static (MsiDeviceInfo Device, string? HardwareId)[] Inventory(MsiPsuIdentity identity, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var inventory = new List<(MsiDeviceInfo, string?)>();

        foreach (var device in SupportedDevices())
        {
            inventory.Add((Describe(device), identity.Identify(device, token)));
        }

        return [.. inventory];
    }

    internal static string? HardwareId(int product, string? serial)
    {
        serial = serial?.Trim();
        if (string.IsNullOrEmpty(serial) || serial.All(character => character == '0'))
        {
            return null;
        }

        return $"msi/{product:x4}/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial)))}";
    }

    private static HidDevice[] SupportedDevices() =>
    [
        .. DeviceList.Local.GetHidDevices(MsiPsuModels.VendorId).Where(device => MsiPsuModels.Name(device.VendorID, device.ProductID) is not null)
    ];

    private static Device? SelectDevice(string? path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var devices = SupportedDevices();

        var device = path is not null
            ? devices.SingleOrDefault(item => item.DevicePath == path)
            : devices.Length == 1 ? devices[0] : null;

        return device is null ? null : new Device(device.DevicePath, device.ProductID, () => new MsiPsuTransport(device));
    }

    public MsiSnapshot? Read(MsiOptions options, DateTimeOffset observedAt, CancellationToken cancellationToken)
    {
        options.Validate();

        if (options.FanControl == MsiFanControl.Curve && _power is null && OperatingSystem.IsWindows())
        {
            _power = new MsiPowerNotifications();
            _power.Register(logger);
        }

        if (_power is not null)
        {
            var version = _power.Version;
            if (version != _powerVersion)
            {
                _powerVersion = version;
                PrepareForResume();
            }

            if (_power.Suspended)
            {
                return null;
            }
        }

        var device = _select(options.DevicePath);

        if (device is null)
        {
            Disconnect();
            return null;
        }

        try
        {
            if (_fan.ResumeDevice is { } previous && previous != device.Path)
            {
                throw new IOException("Waiting for the original MSI PSU before resuming the fan curve.");
            }

            if (_deviceId != device.Path || _transport is null)
            {
                Disconnect();
                _transport = device.Open();

                ReadPacket(MsiProtocol.Handshake(), 1, cancellationToken);
                _model = MsiProtocol.Text(ReadRegister(0x11, 1, cancellationToken));
                _revision = MsiProtocol.Text(ReadRegister(0x12, 1, cancellationToken));

                if (!MsiPsuModels.Matches(device.ProductId, _model))
                {
                    throw new IOException("The connected PSU model does not match a supported MSI MPG TS device.");
                }

                _deviceId = device.Path;
                Identity.Connected(_deviceId);
            }

            var freshness = System.Diagnostics.Stopwatch.StartNew();
            var temperature = MsiProtocol.Linear11(ReadRegister(0x30, 2, cancellationToken), 3);
            var currents = MsiProtocol.Currents(ReadRegister(0xE0, 30, cancellationToken));
            var rpm = MsiProtocol.Linear11(ReadRegister(0x40, 2, cancellationToken), 3);

            if (!double.IsFinite(temperature) || temperature is < 0 or > 125
                || !double.IsFinite(rpm) || rpm < 0 || currents.SelectMany(pins => pins).Any(value => !double.IsFinite(value) || value < 0))
            {
                throw new IOException("Invalid MSI temperature, current or fan telemetry.");
            }

            CheckPowerTransition();

            if (freshness.Elapsed > TimeSpan.FromSeconds(5))
            {
                throw new IOException("The MSI fan control sample expired before it could be applied.");
            }

            _fan.Update(options, temperature, observedAt, (packet, length) => ReadPacket(packet, length, cancellationToken));

            var mode = ReadRegister(0x41, 1, cancellationToken)[3];
            var duty = ReadRegister(0x42, 4, cancellationToken)[3];

            if (_fan.ResumeDevice is not null && mode != 1)
            {
                throw new IOException("MSI fan left automatic mode during curve recovery.");
            }

            if (mode is not (1 or 3) || duty > 100)
            {
                throw new IOException("Unknown MSI fan mode or duty response.");
            }

            CheckPowerTransition();

            return new MsiSnapshot(_deviceId!, _model, _revision, observedAt, currents, temperature, rpm, mode == 1, duty)
            {
                TargetFanDutyPercent = _fan.TargetDuty,
                FanControllerState = _fan.State(options),
                FanControllerMessage = _fan.Failure
            };
        }
        catch (TimeoutException) when (PowerChanged || _fan.ResumeDevice is not null)
        {
            PrepareForResume();
            throw;
        }
        catch (Exception exception)
        {
            if (options.FanControl != MsiFanControl.Unmanaged && _transport is not null && _deviceId is not null)
            {
                _fan.Fail(exception, ExchangeWithoutCancellation);
            }

            Disconnect();
            throw;
        }
    }

    public void ReleaseFanControl()
    {
        if (_transport is not null)
        {
            _fan.Release(ExchangeWithoutCancellation);
        }

        _fan.ResetFailure();
        _power?.Dispose();

        _power = null;
        _powerVersion = 0;
    }

    private void PrepareForResume()
    {
        if (_deviceId is not null)
        {
            _fan.SuspendCurve(_deviceId);
        }

        // Try to hand back control on suspend. After wake, never write through the stale handle.
        Disconnect(release: _power?.Suspended == true);
    }

    private bool PowerChanged => _power is not null && _power.Version != _powerVersion;

    private void CheckPowerTransition()
    {
        if (PowerChanged)
        {
            throw new TimeoutException("Windows power state changed during the MSI PSU poll.");
        }
    }

    private byte[] ExchangeWithoutCancellation(byte[] request, int length) => Transport.Exchange(request, length, CancellationToken.None);
    private byte[] ReadRegister(byte register, int length, CancellationToken token) => ReadPacket(MsiProtocol.ReadRequest(register), length, token);
    private IMsiPsuTransport Transport => _transport ?? throw new IOException("MSI PSU disconnected.");

    private byte[] ReadPacket(byte[] request, int length, CancellationToken token)
    {
        CheckPowerTransition();
        var reply = Transport.Exchange(request, length, token);
        CheckPowerTransition();

        return reply;
    }

    private void Disconnect(bool release = true)
    {
        try
        {
            if (release && _transport is not null)
            {
                _fan.Release(ExchangeWithoutCancellation);
            }
        }
        catch (Exception exception)
        {
            _fan.LogRestoreFailure(exception);
        }
        finally
        {
            Identity.Disconnected();
            _transport?.Dispose();
            _transport = null;
            _deviceId = null;
            _fan.Disconnected();
        }
    }

    public void Dispose()
    {
        _power?.Dispose();
        Disconnect();
    }
}
