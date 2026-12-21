using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace RTXLens.App.Views.Shell;

internal class LensWindow : Window
{
    private readonly WindowFrame _frame;

    public LensWindow()
    {
        _frame = new WindowFrame(this);
        Content = _frame;

        if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.HandleDescriptor == "HWND")
        {
            const uint resizeFrame = 0x00040000;
            const uint systemMenu = 0x00080000;

            Win32Properties.AddWindowStylesCallback(this, (style, extendedStyle) =>
                (style | systemMenu | (CanResize ? resizeFrame : 0), extendedStyle));
        }

        ExtendClientAreaToDecorationsHint = true;
        WindowDecorations = WindowDecorations.None;
    }

    public Control? Body
    {
        get => _frame.Body;
        set => _frame.Body = value;
    }

    protected void FitHeightAfterLayout(ScrollViewer content) => Dispatcher.UIThread.Post(() => FitContentHeight(content), DispatcherPriority.Loaded);

    private void FitContentHeight(ScrollViewer content)
    {
        var overflow = content.Extent.Height - content.Viewport.Height;
        if (!IsVisible || WindowState != WindowState.Normal || content.Viewport.Height <= 0 || overflow <= 1)
        {
            return;
        }

        var height = Math.Min(MaxHeight, ClientSize.Height + Math.Ceiling(overflow));
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            var area = screen.WorkingArea;
            height = Math.Min(height, area.Height / screen.Scaling);

            if (height <= ClientSize.Height)
            {
                return;
            }

            var bottommostY = area.Bottom - (int)Math.Ceiling(height * screen.Scaling);
            if (Position.Y > bottommostY)
            {
                Position = new PixelPoint(Position.X, Math.Max(area.Y, bottommostY));
            }
        }

        Height = height;
    }

    protected override Type StyleKeyOverride => typeof(Window);
}
