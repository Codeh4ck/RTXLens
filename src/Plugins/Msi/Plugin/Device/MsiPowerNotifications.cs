using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace RTXLens.Plugins.Msi.Device;

internal sealed class MsiPowerNotifications : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint Suspend = 0x04;
    private const uint ResumeSuspend = 0x07;
    private const uint ResumeAutomatic = 0x12;

    private delegate uint PowerCallback(nint context, uint type, nint setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription
    {
        public nint Callback;
        public nint Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription recipient, out nint registration);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registration);

    private readonly PowerCallback _callback;
    private nint _registration;
    private int _version;

    public MsiPowerNotifications()
    {
        _callback = OnPowerEvent;
    }

    public bool Register(ILogger logger)
    {
        if (_registration != 0)
        {
            return true;
        }

        var subscription = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(_callback) };
        var error = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, ref subscription, out var registration);

        if (error == 0)
        {
            _registration = registration;
            return true;
        }

        logger.LogWarning("Cannot monitor Windows sleep for MSI fan curve recovery (error {Error})", error);
        return false;
    }

    public int Version => Volatile.Read(ref _version);
    public bool Suspended => (Version & 1) != 0;

    internal uint OnPowerEvent(nint context, uint type, nint setting)
    {
        var version = Version;
        var suspended = (version & 1) != 0;

        if ((type == Suspend && !suspended) || (type is ResumeAutomatic or ResumeSuspend && suspended))
        {
            Interlocked.CompareExchange(ref _version, version + 1, version);
        }

        return 0;
    }

    public void Dispose()
    {
        if (_registration != 0)
        {
            PowerUnregisterSuspendResumeNotification(_registration);
            _registration = 0;

            GC.KeepAlive(_callback);
        }
    }
}
