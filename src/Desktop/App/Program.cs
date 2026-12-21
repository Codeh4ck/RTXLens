using Avalonia;
using RTXLens.App.Platform;
using RTXLens.App.Platform.Interop;
using RTXLens.App.Platform.Startup;

namespace RTXLens.App;

internal static class Program
{
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static async Task Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception error)
            {
                DesktopErrorReports.Write(error, "Unhandled desktop exception", crash: true);
            }
        };

        if (OperatingSystem.IsWindows() && args is ["--identify-gpu", var adapter])
        {
            await IdentificationProbe.RunAsync(adapter);
            return;
        }

        if (OperatingSystem.IsWindows() && args is ["--afterburner-config", var id, var path, var hash])
        {
            await Msi.Afterburner.AfterburnerElevatedOperation.RunHelperAsync(id, path, hash);
            return;
        }

        RunOnStaThread(() => RunDesktop(args));
    }

    private static void RunOnStaThread(Action start)
    {
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            start();
            return;
        }

        var thread = new Thread(() => start()) { Name = "RTX Lens UI" };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static void RunDesktop(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = NativeMethods.SetCurrentProcessExplicitAppUserModelID(DesktopBuild.IsDebug ? "Codeh4ck.RTXLens.Debug" : "Codeh4ck.RTXLens");
        }

        using var instance = OperatingSystem.IsWindows() && !args.Contains("--controls-preview", StringComparer.Ordinal)
            ? new SingleInstance()
            : null;

        if (instance is { IsFirst: false })
        {
            if (args.Contains("--warnings", StringComparer.Ordinal))
            {
                instance.RequestWarnings(SingleInstance.WarningDevice(args));
            }
            else
            {
                instance.RequestActivation();
            }

            return;
        }

        Instance = instance;

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}