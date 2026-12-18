using System.IO.MemoryMappedFiles;

namespace RTXLens.App.Platform.Startup;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private readonly EventWaitHandle _warnings;
    private readonly MemoryMappedFile? _warningTarget;
    private readonly MemoryMappedViewAccessor? _port;

    private RegisteredWaitHandle? _activationListener;
    private RegisteredWaitHandle? _warningListener;

    public bool IsFirst { get; }

    public SingleInstance(bool diagnostic = false)
    {
        var name = $@"Local\{DesktopBuild.InstanceName}.{Environment.UserName}";
        if (diagnostic)
        {
            name += ".SmokeTest";
        }

        _mutex = new Mutex(false, name, out var created);

        IsFirst = created;

        if (OperatingSystem.IsWindows())
        {
            // The notifier passes only a COM number to the running desktop. Zero opens the warnings page
            _warningTarget = MemoryMappedFile.CreateOrOpen(name + ".WarningTarget", sizeof(int), MemoryMappedFileAccess.ReadWrite);
            _port = _warningTarget.CreateViewAccessor(0, sizeof(int));
        }

        _warnings = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Warnings");
        _activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
    }

    public static string? WarningDevice(string[]? args) =>
        args is ["--warnings", var device] && PortNumber(device) > 0 ? device : null;

    private static int PortNumber(string? device) =>
        device is not null && device.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(device.AsSpan(3), System.Globalization.NumberStyles.None, null, out var port) && port > 0 ? port : 0;

    public void RequestWarnings(string? device = null)
    {
        // ReSharper disable once InconsistentlySynchronizedField
        _port?.Write(0, PortNumber(device));
        _warnings.Set();
    }

    public void ListenForWarnings(Action<string?> show) =>
        _warningListener = ThreadPool.RegisterWaitForSingleObject(_warnings, (_, _) =>
        {
            int port;
            lock (_warnings)
            {
                if (_port is not { CanRead: true })
                {
                    return;
                }

                port = _port.ReadInt32(0);
            }

            show(port > 0 ? $"com{port}" : null);
        }, null, Timeout.Infinite, false);

    public void RequestActivation() => _activation.Set();

    public void ListenForActivation(Action activate) =>
        _activationListener = ThreadPool.RegisterWaitForSingleObject(_activation, (_, _) => activate(), null,
            Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _activationListener?.Unregister(null);
        _warningListener?.Unregister(null);

        _warnings.Dispose();

        lock (_warnings)
        {
            _port?.Dispose();
            _warningTarget?.Dispose();
        }

        _activation.Dispose();
        _mutex.Dispose();
    }
}
