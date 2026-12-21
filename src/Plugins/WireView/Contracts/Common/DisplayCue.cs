using RTXLens.Contracts.Discovery;

namespace RTXLens.Plugins.WireView.Contracts.Common;

public static class DisplayCue
{
    private static readonly (string Name, uint Color)[] Palette =
    [
        ("Green", 0xFF007338), ("Purple", 0xFF8224BC), ("Blue", 0xFF005ECC),
        ("Orange", 0xFFAF4800), ("Pink", 0xFFBA0066), ("Red", 0xFFBC1515)
    ];

    public static uint? GetColor(string cue)
    {
        foreach (var (name, color) in Palette)
        {
            if (name == cue)
            {
                return color;
            }
        }

        return null;
    }

    public static (DeviceDisplayConfig Display, string Cue) Create(DeviceDisplayConfig display, DisplayRequest request)
    {
        if (request.Rotate || display.BackgroundColor is null || display.BackgroundBitmapId is not (1 or 2 or 255) || display.Inversion is > 1)
        {
            return display.Rotation > 1
                ? throw new ArgumentException("The current display orientation cannot be restored.")
                : (display with { Rotation = (byte)(1 - display.Rotation) }, "Rotated 180°");
        }

        if (request.Color < 0 || request.Color >= Palette.Length)
        {
            throw new ArgumentException("Select a supported identification color.");
        }

        var (name, color) = Palette[request.Color];
        if (color == display.BackgroundColor)
        {
            return Create(display, request with { Rotate = true });
        }

        return (display with
        {
            BackgroundColor = color, BackgroundBitmapId = 255, Inversion = 0,
            PrimaryColor = 0xFFFFFFFF, SecondaryColor = 0xFFFFFFFF, HighlightColor = 0xFFFFFFFF
        }, name);
    }
}
