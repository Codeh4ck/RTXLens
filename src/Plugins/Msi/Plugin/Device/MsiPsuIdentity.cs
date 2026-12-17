using HidSharp;
using System.ComponentModel;
using JetBrains.Annotations;
using RTXLens.Plugins.Msi.Protocol;

namespace RTXLens.Plugins.Msi.Device;

internal sealed class MsiPsuIdentity
{
    private sealed class Connection(string path)
    {
        public string Path { get; } = path;
        public string? HardwareId { get; set; }
    }

    private volatile Connection? _active;

    public void Connected(string path) => _active = new Connection(path);
    public void Disconnected() => _active = null;

    public string? Identify(HidDevice device, CancellationToken token) =>
        Identify(device.DevicePath, device.ProductID, device.GetSerialNumber, connected =>
        {
            using var transport = new MsiPsuTransport(device);
            return ReadSerial(device.ProductID, connected, (packet, length) => transport.Exchange(packet, length, token));
        }, token);

    internal string? Identify(string path, int product, Func<string?> usbSerial, Func<bool, string?> protocolSerial, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        // Only the monitored connection has a reliable disconnect notification. A USB path can be reused.
        var connection = _active;
        if (connection?.Path != path)
        {
            connection = null;
        }

        if (connection?.HardwareId is { } cached)
        {
            return cached;
        }

        string? id = null;
        try
        {
            id = MsiPsuReader.HardwareId(product, usbSerial());
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            // Some TS units expose the serial only through the manufacturer register.
        }

        if (id is null)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                id = MsiPsuReader.HardwareId(product, protocolSerial(connection is not null));
            }
            catch (Exception error) when (IsUnavailable(error))
            {
                // Optional identification must not hide a PSU or affect fan control.
            }
        }

        token.ThrowIfCancellationRequested();
        if (connection is not null)
        {
            if (connection != _active)
            {
                return null;
            }

            connection.HardwareId = id;
        }

        return id;
    }

    private static bool IsUnavailable(Exception error) =>
        error is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException or Win32Exception;

    internal static string? ReadSerial(int product, bool connected, [InstantHandle] Func<byte[], int, byte[]> exchange)
    {
        if (!connected)
        {
            exchange(MsiProtocol.Handshake(), 1);
            var model = MsiProtocol.Text(exchange(MsiProtocol.ReadRequest(0x11), 1));
            if (!MsiPsuModels.Matches(product, model))
            {
                return null;
            }
        }

        return MsiProtocol.Serial(exchange(MsiProtocol.ReadRequest(0x13), 1));
    }
}
