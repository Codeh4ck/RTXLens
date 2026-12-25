using System.Diagnostics;
using HidSharp;
using RTXLens.Plugins.Msi.Protocol;

namespace RTXLens.Plugins.Msi.Device;

internal interface IMsiPsuTransport : IDisposable
{
    byte[] Exchange(byte[] packet, int minimumPayload, CancellationToken token);
}

internal sealed class MsiPsuTransport : IMsiPsuTransport
{
    private readonly HidStream _stream;
    private readonly MsiPsuMutex _msiPsuMutex;

    public MsiPsuTransport(HidDevice device)
    {
        _msiPsuMutex = new MsiPsuMutex();
        try
        {
            if (device.GetMaxInputReportLength() != 65 || device.GetMaxOutputReportLength() != 65)
            {
                throw new IOException("Unsupported MSI HID report layout.");
            }

            _stream = device.Open();
            _stream.WriteTimeout = 500;
        }
        catch
        {
            _msiPsuMutex.Dispose();
            throw;
        }
    }

    public byte[] Exchange(byte[] packet, int minimumPayload, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _msiPsuMutex.Acquire();

        try
        {
            _stream.ReadTimeout = 1;

            var drained = false;
            for (var count = 0; count < 64; count++)
            {
                try
                {
                    _stream.Read();
                }
                catch (TimeoutException)
                {
                    drained = true;
                    break;
                }
            }

            if (!drained)
            {
                throw new IOException("PSU input queue is busy; skipping this transaction.");
            }

            token.ThrowIfCancellationRequested();

            _stream.Write(packet);

            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 500)
            {
                token.ThrowIfCancellationRequested();

                _stream.ReadTimeout = 100;
                byte[] raw;

                try
                {
                    raw = _stream.Read();
                }
                catch (TimeoutException)
                {
                    continue;
                }

                if (MsiProtocol.MatchReply(packet, raw, minimumPayload) is { } reply)
                {
                    return reply;
                }
            }

            throw new TimeoutException($"No matching MSI PSU reply within 500 ms (command 0x{packet[1]:X2}, register 0x{packet[2]:X2}).");
        }
        finally
        {
            _msiPsuMutex.Release();
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _msiPsuMutex.Dispose();
    }
}
