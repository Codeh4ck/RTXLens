using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using RTXLens.App.Controls.Charts;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Performance.Comparison;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow
{
    private readonly List<PlotCard> _cards = [];
    private CancellationTokenSource? _plotRequest;
    private ComparisonInterval? _view;
    private double? _cursor;
    private XyLineChart? _hoverChart;
    private bool _syncingCharts;

    private void RebuildCharts()
    {
        _plots.Children.Clear();
        _cards.Clear();
        _hoverChart = null;
        _cursor = null;
        foreach (var selection in _selections.Where(item => item.Selected)
                     .OrderByDescending(item => item.Choice.Metric.Metric == Contracts.Enums.SensorMetric.FrameTime))
        {
            if ((selection.Choice.CanPair && !selection.Paired) || (selection.Baseline is null && selection.Comparison is null))
            {
                _plots.Children.Add(DashboardSection(selection.Choice.Name, null,
                    Caption("Choose the recorded sources in the metric options.")));
                continue;
            }

            var overlay = CreateChart();
            var difference = CreateChart();
            var readout = Caption("Move the pointer over a chart to compare values.");
            var showDifference = new CheckBox { Content = "Show difference", IsChecked = selection.Difference,
                HorizontalAlignment = HorizontalAlignment.Right, IsVisible = selection is { Paired: true, Choice.Metric.CanSubtract: true } };
            var card = new PlotCard(selection, overlay, difference, readout);
            difference.IsVisible = showDifference.IsVisible && selection.Difference;
            showDifference.IsCheckedChanged += (_, _) =>
            {
                selection.Difference = showDifference.IsChecked == true;
                difference.IsVisible = selection.Difference;
                QueuePlots();
            };
            _cards.Add(card);
            var top = Columns(readout, showDifference);
            var content = new StackPanel { Spacing = 6, Children = { top, overlay, difference } };
            var panel = DashboardSection(selection.Choice.Name, null, content);
            panel.Padding = new Thickness(12);
            _plots.Children.Add(panel);
        }

        if (_plots.Children.Count == 0)
        {
            _plots.Children.Add(DashboardSection("Charts", null, Caption("Select a metric to plot the recordings.")));
        }

        SetView(_view);
        UpdateGuides();
    }

    private XyLineChart CreateChart()
    {
        var chart = new XyLineChart { Height = 225, ShowLegendValues = true };
        chart.PropertyChanged += (_, args) =>
        {
            if (!_syncingCharts && args.Property == XyLineChart.VisibleXRangeProperty && _runs is not null)
            {
                if (chart.VisibleXRange is { } view)
                {
                    SetView(new(view.Minimum, view.Maximum));
                }
                else
                {
                    SetView(null);
                }
            }
        };
        chart.HoverPositionChanged += position => UpdateCursor(position, chart);
        chart.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Width - args.PreviousSize.Width) > 10)
            {
                QueuePlots();
            }
        };
        return chart;
    }

    private void SetView(ComparisonInterval? requested)
    {
        if (_runs is not { } runs)
        {
            return;
        }

        var extent = runs.Extent;
        if (extent.Duration == 0)
        {
            extent = new(extent.Start, extent.Start + 1);
        }

        var viewport = requested?.Intersect(extent);
        _view = viewport is { Duration: > 0 } range && range.Duration < extent.Duration ? range : null;
        _syncingCharts = true;
        try
        {
            foreach (var card in _cards)
            {
                SetAxis(card.Overlay);
                SetAxis(card.Difference);
            }
        }
        finally
        {
            _syncingCharts = false;
        }

        QueuePlots();
        return;

        void SetAxis(XyLineChart chart)
        {
            chart.XAxis = new(new(extent.Start, extent.End), Formatter: FormatTime,
                ReadoutFormatter: PreciseTime);
            chart.VisibleXRange = _view is { } visible ? new(visible.Start, visible.End) : null;
        }
    }

    private void UpdateGuides()
    {
        if (_runs is not { } runs)
        {
            return;
        }

        var boundary = runs.Overlap;
        XyGuide[] guides = boundary.Duration > 0
            ? [new(XyAxisDirection.X, boundary.Start, Brushes.Gray), new(XyAxisDirection.X, boundary.End, Brushes.Gray),
                new(XyAxisDirection.X, _range.Start), new(XyAxisDirection.X, _range.End)]
            : [];
        foreach (var card in _cards)
        {
            card.Overlay.Guides = card.Selection.Choice.Metric.Metric == Contracts.Enums.SensorMetric.FrameTime
                ? [.. guides, new XyGuide(XyAxisDirection.Y, _pacingBudget.Milliseconds, _pacingBudget.GuideBrush)]
                : guides;
            card.Difference.Guides = [.. guides, new XyGuide(XyAxisDirection.Y, 0, Brushes.Gray)];
        }
    }

    private void UpdateCursor(double? position, XyLineChart? source = null)
    {
        _cursor = position;
        _hoverChart = position.HasValue ? source : null;

        foreach (var card in _cards)
        {
            card.Overlay.LinkedHover = ReferenceEquals(card.Overlay, source) ? null : position;
            card.Difference.LinkedHover = ReferenceEquals(card.Difference, source) ? null : position;
            UpdateReadout(card);
        }
    }

    private void UpdateReadout(PlotCard card)
    {
        var (left, right) = Signals(card.Selection);
        if (_cursor is not { } time || left is null || right is null || !card.Selection.Choice.Metric.CanSubtract)
        {
            card.Readout.Text = card.Selection.Paired ? "Hover to read both runs"
                : left is not null ? $"Recorded in {_baseline.Name}" : $"Recorded in {_comparison.Name}";
            return;
        }

        var difference = left.ValueAt(time) is { } a && right.ValueAt(time) is { } b ? b - a : (double?)null;
        card.Readout.Text = $"{PreciseTime(time)}  ·  Δ {FormatDelta(difference, card.Selection.Choice.Metric.Unit)}";
    }

    private (ComparisonSignal? Baseline, ComparisonSignal? Comparison) Signals(MetricSelection selection) => _runs is { } runs
        ? (selection.Baseline is { } baseline ? new(baseline, runs.BaselineAnchor) : null,
            selection.Comparison is { } comparison ? new(comparison, runs.ComparisonAnchor) : null)
        : (null, null);

    private void QueuePlots()
    {
        if (_closed || _runs is null)
        {
            return;
        }

        _plotRequest?.Cancel();
        _ = DrawPlotsAsync();
    }

    private async Task DrawPlotsAsync()
    {
        if (_closed || _runs is not { } runs || _cards.Count == 0)
        {
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _plotRequest = request;
        var token = request.Token;
        try
        {
            await Task.Delay(120, token);
            var viewport = _view ?? runs.Extent;
            if (viewport.Duration == 0)
            {
                viewport = new(viewport.Start, viewport.Start + 1);
            }

            var input = _cards.Select(card =>
            {
                var (baseline, comparison) = Signals(card.Selection);
                return new PlotInput(card, baseline, comparison, (int)card.Overlay.Bounds.Width, card.Difference.IsVisible);
            }).ToArray();

            var plots = await Task.Run(() => input.Select(plot => new PlotData(plot,
                Points(plot.Baseline, plot.Width), Points(plot.Comparison, plot.Width),
                plot is { Difference: true, Baseline: { } left, Comparison: { } right }
                    ? ComparisonPlotSamples.Reduce(ComparisonAnalysis.Difference(left, right, viewport, token), viewport, plot.Width, token)
                    : [])).ToArray(), token);

            PerformanceSample[] Points(ComparisonSignal? signal, int width) => signal is null ? []
                : ComparisonPlotSamples.Reduce(signal.PlotSamples(viewport), viewport, width, token);

            if (!token.IsCancellationRequested)
            {
                foreach (var plot in plots)
                {
                    Draw(plot);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_plotRequest, request))
            {
                _plotRequest = null;
            }
        }

    }

    private void Draw(PlotData plot)
    {
        var card = plot.Input.Card;
        var lines = new List<XySeries>();
        if (plot.Input.Baseline is { } baseline)
        {
            lines.Add(Line(_baseline.Name, plot.Baseline, BaselineColor, baseline.Trace));
        }

        if (plot.Input.Comparison is { } comparison)
        {
            lines.Add(Line(_comparison.Name, plot.Comparison, ComparisonColor, comparison.Trace) with { LineStyle = DashStyle.Dash });
        }

        var trace = plot.Input.Baseline?.Trace ?? plot.Input.Comparison!.Trace;
        var points = plot.Baseline.Concat(plot.Comparison);
        if (trace.IsFrameTime)
        {
            points = points.Append(new PerformanceSample(0, _pacingBudget.Milliseconds));
        }

        card.Overlay.YAxis = Axis(points, trace.Unit, trace.FormatValue);
        card.Overlay.HoverLookup = (time, samples) =>
        {
            var index = 0;
            if (plot.Input.Baseline is { } left)
            {
                samples[index++] = At(left, time);
            }

            if (plot.Input.Comparison is { } right)
            {
                samples[index] = At(right, time);
            }
        };
        card.Overlay.Series = lines;

        if (plot.Input is { Difference: true, Baseline: { } a, Comparison: { } b })
        {
            var unit = trace.Unit;
            card.Difference.YAxis = Axis(plot.Difference, "Difference", value => FormatDelta(value, unit), includeZero: true);
            card.Difference.HoverLookup = (time, samples) =>
                samples[0] = a.ValueAt(time) is { } left && b.ValueAt(time) is { } right ? new(time, right - left) : null;
            card.Difference.Series = [new($"{_comparison.Name} − {_baseline.Name}", ConvertPoints(plot.Difference),
                DifferenceColor, value => FormatDelta(value, unit)) { Stepped = trace.Stepped }];
        }

        UpdateReadout(card);
    }

    private IBrush BaselineColor => new SolidColorBrush(Color.Parse(ActualThemeVariant == ThemeVariant.Light ? "#00776D" : "#39E5CE"));
    private IBrush ComparisonColor => new SolidColorBrush(Color.Parse(ActualThemeVariant == ThemeVariant.Light ? "#6340AB" : "#BEB0FF"));
    private IBrush DifferenceColor => new SolidColorBrush(Color.Parse(ActualThemeVariant == ThemeVariant.Light ? "#995200" : "#FFC471"));

    private static XySeries Line(string label, PerformanceSample[] points, IBrush color, PerformanceTrace trace) =>
        new(label, ConvertPoints(points), color, trace.FormatValue) { Stepped = trace.Stepped };

    private static XySample[] ConvertPoints(PerformanceSample[] points) => [.. points.Select(point => new XySample(point.Seconds, point.Value))];

    private static XySample? At(ComparisonSignal signal, double time)
    {
        if (signal.Trace.IsFrameTime)
        {
            return signal.RecordedFrameAt(time) is { } frame ? new XySample(frame.Seconds, frame.Value) : null;
        }

        return signal.ValueAt(time) is { } value ? new XySample(time, value) : null;
    }

    private static XyAxis Axis(IEnumerable<PerformanceSample> points, string title, Func<double, string> format, bool includeZero = false)
    {
        var minimum = includeZero ? 0 : double.PositiveInfinity;
        var maximum = includeZero ? 0 : double.NegativeInfinity;
        foreach (var point in points)
        {
            if (point.Value is { } value)
            {
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }
        }

        var padding = Math.Max((maximum - minimum) * 0.08, 0.05);
        var lower = minimum - padding;
        var upper = maximum + padding;
        var range = double.IsFinite(upper - lower) && upper > lower ? new XyRange(lower, upper) : new XyRange(0, 1);
        return new(range, Title: title, Formatter: format);
    }

    private static string FormatDelta(double? value, string unit) => value is { } delta && double.IsFinite(delta)
        ? $"{delta:+0.##;−0.##;0} {unit}".TrimEnd() : "—";

    private static string PreciseTime(double seconds)
    {
        var fraction = (int)Math.Round((Math.Abs(seconds) % 1) * 1000);
        if (fraction == 1000)
        {
            return $"{FormatTime(Math.Round(seconds))}.000";
        }

        return $"{FormatTime(seconds)}.{fraction:000}";
    }

    private void NamesChanged()
    {
        if (_runs is not null)
        {
            UpdateGuides();
            QueuePlots();
            if (_lastAnalysis is { } result)
            {
                RenderAnalysis(result);
            }
        }
    }

    private void CancelWork()
    {
        _plotRequest?.Cancel();
        _analysisRequest?.Cancel();
    }

    private sealed record PlotCard(MetricSelection Selection, XyLineChart Overlay, XyLineChart Difference, TextBlock Readout);
    private sealed record PlotInput(PlotCard Card, ComparisonSignal? Baseline, ComparisonSignal? Comparison, int Width, bool Difference);
    private sealed record PlotData(PlotInput Input, PerformanceSample[] Baseline, PerformanceSample[] Comparison, PerformanceSample[] Difference);
}
