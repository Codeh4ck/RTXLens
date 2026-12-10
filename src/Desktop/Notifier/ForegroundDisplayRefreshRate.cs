using System.Runtime.InteropServices;

namespace RTXLens.Notifier;

internal static class ForegroundDisplayRefreshRate
{
    internal static int? Read(nint window)
    {
        const uint defaultToPrimary = 1;
        const int verticalRefresh = 116;

        var monitor = MonitorFromWindow(window, defaultToPrimary);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        var device = monitor != 0 && GetMonitorInfo(monitor, ref info) ? info.DeviceName : null;
        var context = CreateDC(device ?? "DISPLAY", null, 0, 0);
        
        if (context == 0)
        {
            return null;
        }

        try
        {
            var refresh = GetDeviceCaps(context, verticalRefresh);
            return refresh > 1 ? refresh : null;
        }
        finally
        {
            DeleteDC(context);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor;
        public Rect WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDC(string driver, string? device, nint port, nint initialization);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int GetDeviceCaps(nint context, int index);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint context);
}
