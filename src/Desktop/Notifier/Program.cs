using Avalonia;
using RTXLens.App.Platform;

namespace RTXLens.Notifier;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var preview = args is ["--preview"];

        using var notifierInstanceMutex = new Mutex(false, @"Local\" + DesktopBuild.InstanceName + ".Notifier", out var first);
        using var previewEventWaitHandle = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + DesktopBuild.InstanceName + ".Notifier.Preview");

        if (!first)
        {
            if (preview)
            {
                previewEventWaitHandle.Set();
            }
            return;
        }
        if (preview)
        {
            previewEventWaitHandle.Set();
        }

        PreviewEventWaitHandle = previewEventWaitHandle;
        AppBuilder.Configure<NotifierApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    internal static EventWaitHandle PreviewEventWaitHandle { get; private set; } = null!;
}
