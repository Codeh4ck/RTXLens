using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace RTXLens.App.Views.Performance;

internal sealed class FrameBudgetPicker : ComboBox
{
    private sealed record Target(int Fps)
    {
        public double Milliseconds => 1000d / Fps;
        public override string ToString() => $"{Fps} FPS · {Milliseconds:0.##} ms";
    }

    public FrameBudgetPicker()
    {
        ItemsSource = new[]
        {
            new Target(30),
            new Target(60),
            new Target(90),
            new Target(120),
            new Target(144),
            new Target(165),
            new Target(240),
            new Target(360)
        };

        SelectedIndex = 1;
        MinWidth = 122;

        AutomationProperties.SetName(this, "Frame budget");
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    public double Milliseconds => ((Target?)SelectedItem)?.Milliseconds ?? 1000d / 60;

    public IBrush GuideBrush =>
        Application.Current?.TryGetResource("WarningBrush", ActualThemeVariant, out var value) == true && value is IBrush brush ? brush : Brushes.DarkOrange;
}
