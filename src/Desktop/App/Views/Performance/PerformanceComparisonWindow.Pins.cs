using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Controls;
using RTXLens.Presentation.Performance.Comparison;
using RTXLens.Presentation.Settings;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow
{
    private const int PinCount = 6;
    private const int PinAxisSteps = 4;
    private const double PinPlotHeight = 208;

    private void RenderPinComparison(ComparisonAnalysis.Pins pins)
    {
        if (pins.Rows.All(row => row.Statistics.Average.CoveredSeconds <= 0))
        {
            _pinResults.Children.Add(Caption("No shared pin readings in the selected range."));
            return;
        }

        var baselineColor = BaselineColor;
        var comparisonColor = ComparisonColor;

        var maximum = PinAxisMaximum(pins.Rows.SelectMany(row => new[]
        {
            row.Statistics.Peak.Baseline, row.Statistics.Peak.Comparison
        }).Max() ?? 0);

        _pinResults.Children.Add(Wrap(
            PinLegend(_baseline.Name, baselineColor),
            PinLegend(_comparison.Name, comparisonColor),
            PinLegend("Peak marker", null)));

        var plot = new Grid { RowDefinitions = new RowDefinitions($"{PinPlotHeight},Auto"), ColumnSpacing = 6, RowSpacing = 10 };
        plot.ColumnDefinitions.Add(new ColumnDefinition(48, GridUnitType.Pixel));

        for (var index = 0; index < PinCount; index++)
        {
            plot.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        for (var index = 0; index <= PinAxisSteps; index++)
        {
            var offset = PinPlotHeight * index / PinAxisSteps;
            var tick = Caption(FormatValue(maximum * (PinAxisSteps - index) / PinAxisSteps, "A"));

            tick.HorizontalAlignment = HorizontalAlignment.Right;
            tick.VerticalAlignment = index == PinAxisSteps ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            tick.Margin = new Thickness(0, index == PinAxisSteps ? 0 : offset - 7, 2, 0);

            plot.Children.Add(tick);

            var line = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, Math.Min(offset, PinPlotHeight - 1), 0, 0),
                [!Border.BackgroundProperty] = new DynamicResourceExtension(DesktopBrushes.PanelBorder)
            };

            Grid.SetColumn(line, 1);
            Grid.SetColumnSpan(line, PinCount);

            plot.Children.Add(line);
        }

        for (var pin = 1; pin <= PinCount; pin++)
        {
            var stats = pins.Rows.FirstOrDefault(row => row.Pin == pin)?.Statistics;
            var first = PinRun(pin, _baseline.Name, stats?.Average.Baseline, stats?.Peak.Baseline, maximum, baselineColor);
            var second = PinRun(pin, _comparison.Name, stats?.Average.Comparison, stats?.Peak.Comparison, maximum, comparisonColor);
            var tracks = Columns(first.Track, second.Track);

            tracks.ColumnSpacing = 5;
            tracks.HorizontalAlignment = HorizontalAlignment.Center;

            Grid.SetColumn(tracks, pin);
            plot.Children.Add(tracks);

            var readings = Columns(first.Value, second.Value);
            readings.ColumnSpacing = 4;

            var details = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = $"Pin {pin}", HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeight.SemiBold },
                    readings,
                    CenteredCaption($"Avg Δ {FormatDelta(stats?.Average.Comparison - stats?.Average.Baseline, "A")}"),
                    CenteredCaption($"Peak Δ {FormatDelta(stats?.Peak.Comparison - stats?.Peak.Baseline, "A")}"),
                    CenteredCaption(Coverage(stats?.Average.CoveredSeconds ?? 0))
                }
            };

            Grid.SetColumn(details, pin);
            Grid.SetRow(details, 1);

            plot.Children.Add(details);
        }

        _pinResults.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 14, 10, 10),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("InsetBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(DesktopBrushes.PanelBorder),
            Child = plot
        });

        var spread = pins.PeakSpread;
        _pinResults.Children.Add(DashboardSection("Peak pin spread", null, Columns(
            SpreadValue(_baseline.Name, FormatValue(spread.Baseline, "A"), baselineColor),
            SpreadValue(_comparison.Name, FormatValue(spread.Comparison, "A"), comparisonColor),
            SpreadValue($"Difference · {Coverage(spread.CoveredSeconds)}", FormatDelta(spread.Comparison - spread.Baseline, "A"), null))));
    }

    private static double PinAxisMaximum(double largest)
    {
        var minimumStep = largest / PinAxisSteps;
        if (!double.IsFinite(minimumStep) || minimumStep <= 0)
        {
            return 1;
        }

        double[] increments = [1, 2, 2.5, 5, 10];

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(minimumStep)));
        var step = increments.FirstOrDefault(increment => increment * magnitude >= minimumStep) * magnitude;
        var maximum = step * PinAxisSteps;

        return maximum >= largest && double.IsFinite(maximum) ? maximum : largest;
    }

    private static (PinTrack Track, TextBlock Value) PinRun(int pin, string run, double? mean, double? peak, double limit, IBrush color)
    {
        var track = new PinTrack
        {
            Width = 25,
            Height = PinPlotHeight,
            FillFraction = (mean ?? 0) / limit,
            PeakFraction = peak / limit,
            FillBrush = color,
            [!PinTrack.TrackBrushProperty] = new DynamicResourceExtension("TrackBrush"),
            [!PinTrack.PeakBrushProperty] = new DynamicResourceExtension("TextBrush")
        };

        var detail = $"{run} · Pin {pin} · Average {FormatValue(mean, "A")} · Peak {FormatValue(peak, "A")}";

        AutomationProperties.SetName(track, detail);
        ToolTip.SetTip(track, detail);

        var text = CenteredCaption(FormatValue(mean, "A"));
        text.Foreground = color;
        text.FontWeight = FontWeight.SemiBold;

        ToolTip.SetTip(text, detail);

        return (track, text);
    }

    private static Control PinLegend(string label, IBrush? color)
    {
        var mark = new Border { Width = 15, Height = color is null ? 2 : 9, CornerRadius = new CornerRadius(2) };

        if (color is null)
        {
            mark[!Border.BackgroundProperty] = new DynamicResourceExtension("TextBrush");
        }
        else
        {
            mark.Background = color;
        }

        return new Border
        {
            Padding = new Thickness(8, 4),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { mark, Caption(label) } }
        };
    }

    private static TextBlock CenteredCaption(string text)
    {
        var caption = Caption(text);
        caption.TextAlignment = TextAlignment.Center;
        caption.HorizontalAlignment = HorizontalAlignment.Center;

        return caption;
    }

    private static Control SpreadValue(string title, string number, IBrush? color)
    {
        var value = new TextBlock { Text = number, FontSize = 17, FontWeight = FontWeight.SemiBold };
        if (color is not null)
        {
            value.Foreground = color;
        }

        return new StackPanel { Spacing = 2, Children = { Caption(title), value } };
    }

    private string Coverage(double seconds) => _range.Duration > 0 ? $"{Math.Clamp(seconds / _range.Duration, 0, 1):P0} shared" : "No shared data";
}
