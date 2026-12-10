using Avalonia.Media;

namespace RTXLens.App.Controls.Charts;

public readonly record struct XySample(double X, double? Y);

public sealed record XySeries(string Label, ReadOnlyMemory<XySample> Samples, IBrush Brush, Func<double, string>? FormatValue = null)
{
    public bool Stepped { get; init; }
    public IDashStyle? LineStyle { get; init; }
}