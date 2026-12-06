using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia.Threading;
using RTXLens.Contracts.Monitoring;

namespace RTXLens.Notifier;

internal sealed class ForegroundWindowReporter : IDisposable
{
    private const uint ForegroundChanged = 3;
    private const uint OutOfContext = 0;

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    // ReSharper disable once PrivateFieldCanBeConvertedToLocalVariable
    private readonly WinEventCallback _callback;

    private readonly DispatcherTimer _heartbeat = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Channel<ForegroundWindow> _foreground = Channel.CreateBounded<ForegroundWindow>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = true
    });

    private nint _hook;

    private readonly record struct ForegroundWindow(int ProcessId, nint Handle);

    internal ForegroundWindowReporter()
    {
        _callback = (_, _, window, _, _, _, _) => Publish(window);

        _hook = SetWinEventHook(ForegroundChanged, ForegroundChanged, 0, _callback, 0, 0, OutOfContext);

        _heartbeat.Tick += (_, _) => Publish(GetForegroundWindow());
        _heartbeat.Start();

        Publish(GetForegroundWindow());
    }

    private void Publish(nint window)
    {
        var processId = 0u;

        if (window != 0 && window != GetShellWindow())
        {
            GetWindowThreadProcessId(window, out processId);
        }

        _foreground.Writer.TryWrite(new ForegroundWindow((int)processId, window));
    }

    internal async Task RunAsync(Func<string> serviceAddress, CancellationToken token)
    {
        using var process = Process.GetCurrentProcess();
        var session = process.SessionId;

        try
        {
            await foreach (var foreground in _foreground.Reader.ReadAllAsync(token))
            {
                if (!Uri.TryCreate(serviceAddress(), UriKind.Absolute, out var address) || !address.IsLoopback || address.Scheme is not ("http" or "https"))
                {
                    continue;
                }

                try
                {
                    var route = $"{ServiceRoutes.ForegroundFrameRate}/{session}/{foreground.ProcessId}";
                    if (ForegroundDisplayRefreshRate.Read(foreground.Handle) is { } displayHz)
                    {
                        route += "?displayHz=" + displayHz.ToString(CultureInfo.InvariantCulture);
                    }

                    using var response = await Http.PostAsync(new Uri(address, route), null, token);
                }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
                {
                    // The next heartbeat will try again when the service is available.
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        _heartbeat.Stop();
        if (_hook != 0)
        {
            UnhookWinEvent(_hook);
            _hook = 0;
        }

        _foreground.Writer.TryComplete();
    }

    private delegate void WinEventCallback(nint hook, uint type, nint window, int objectId, int childId, uint threadId, uint time);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventCallback callback, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
