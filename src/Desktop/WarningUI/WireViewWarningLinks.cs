using Avalonia.Controls;
using RTXLens.Contracts.Warnings;
using RTXLens.Plugins.WireView.Contracts;

namespace RTXLens.WarningUI;

public sealed class WireViewWarningLinks : WrapPanel
{
    private string[] _devices = [];

    public WireViewWarningLinks()
    {
        ItemSpacing = 8;
        LineSpacing = 6;
        IsVisible = false;
    }

    public Action<string>? OpenDevice { get; set; }

    public void Update(IEnumerable<WarningState> warnings)
    {
        var devices = warnings.Where(IsWireView).Select(state => state.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_devices.SequenceEqual(devices))
        {
            return;
        }

        _devices = devices;
        Children.Clear();

        foreach (var device in devices)
        {
            Children.Add(Link(device, id => OpenDevice?.Invoke(id)));
        }

        IsVisible = devices.Length > 0 && OpenDevice is not null;
    }

    public static bool IsWireView(WarningState state) => state.PluginId == WireViewIdentity.Id && !string.IsNullOrWhiteSpace(state.DeviceId);

    internal static string Label(string device)
    {
        const string prefix = "debug-wireview-gpu-";

        return device.StartsWith(prefix, StringComparison.Ordinal) ? $"GPU {device[prefix.Length..]}"
            : device.StartsWith("debug-wireview-live-", StringComparison.Ordinal) ? "Installed GPU"
            : device == "debug-" + WireViewIdentity.Id ? "Standalone"
            : device.ToUpperInvariant();
    }

    public static Button Link(string device, Action<string> open)
    {
        var button = new Button { Content = $"WireView · {Label(device)}", Classes = { "desktop-action", "error-action" } };
        button.Click += (_, _) => open(device);

        return button;
    }
}
