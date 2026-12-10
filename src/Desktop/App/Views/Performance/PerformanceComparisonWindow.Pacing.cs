using Avalonia.Controls;
using Avalonia.Layout;
using RTXLens.Contracts.Enums;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Performance.Comparison;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow
{
    private readonly FrameBudgetPicker _pacingBudget = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _pacingResults = new() { Spacing = 12 };

    private Control CreateFramePacing()
    {
        _pacingBudget.SelectionChanged += (_, _) =>
        {
            UpdateGuides();
            QueuePlots();
            QueueAnalysis();
        };

        var body = new StackPanel
        {
            Spacing = 10,
            Children = { Labeled("Frame budget", _pacingBudget), _pacingResults }
        };

        return ToolSection("Frame pacing", body);
    }

    private static FramePacingAnalysis.Summary MeasurePacing(PerformanceChartFrame frame, double anchor, ComparisonInterval range, double budget, CancellationToken token)
    {
        var series = frame.Series.FirstOrDefault(item => item.Trace.IsFrameTime);
        return FramePacingAnalysis.Measure(series is null ? null : new ComparisonSignal(series, anchor), range, budget, token);
    }

    private void RenderPacing(FramePacingResult result)
    {
        _pacingResults.Children.Clear();

        var baseline = result.Baseline;
        var comparison = result.Comparison;

        if (baseline.Frames == 0 && comparison.Frames == 0)
        {
            _pacingResults.Children.Add(Caption("No displayed frames in this range. Select Frame time in Performance Chart before recording."));
            return;
        }

        _pacingResults.Children.Add(Caption($"{PreciseTime(_range.Start)} to {PreciseTime(_range.End)} · "
            + "Uses the measured frames in each run. Lower frame times are better."));

        string[][] stats =
        [
            ["Measured frames", Count(baseline), Count(comparison)],
            ["Median frame time", FrameTime(baseline.Median), FrameTime(comparison.Median)],
            ["99th-percentile frame time", FrameTime(baseline.P99), FrameTime(comparison.P99)],
            ["Longest frame", FrameTime(baseline.Longest), FrameTime(comparison.Longest)],
            [$"Frames over {FrameTime(result.Budget)}", OverBudget(baseline), OverBudget(comparison)]
        ];

        _pacingResults.Children.Add(AnalysisTable(["Metric", _baseline.Name, _comparison.Name], "1.5*,*,*", stats));

        var worst = baseline.Slowest
            .Select(sample => (Sample: sample, Name: _baseline.Name))
            .Concat(comparison.Slowest.Select(sample => (Sample: sample, Name: _comparison.Name)))
            .OrderByDescending(row => row.Sample.Value)
            .ThenBy(row => row.Sample.Seconds)
            .Take(FramePacingAnalysis.SlowFrameLimit)
            .ToArray();

        if (worst.Length == 0)
        {
            _pacingResults.Children.Add(Caption("No frames exceeded the selected budget."));
            return;
        }

        var rows = worst
            .Select(row => new[] { row.Name, PreciseTime(row.Sample.Seconds), FrameTime(row.Sample.Value), FrameTime(row.Sample.Value - result.Budget) })
            .ToArray();

        var table = AnalysisTable(["Run", "Time", "Frame time", "Over budget"], "1.4*,*,*,*", rows, out var list);

        var jump = ActionButton("Jump to chart", "chart-fit", JumpToSelected);
        jump.HorizontalAlignment = HorizontalAlignment.Left;
        jump.IsEnabled = false;

        list.SelectionChanged += (_, _) => jump.IsEnabled = list.SelectedIndex >= 0;
        list.DoubleTapped += (_, _) => JumpToSelected();

        var heading = Caption(worst.Length == FramePacingAnalysis.SlowFrameLimit
            ? $"Slowest {FramePacingAnalysis.SlowFrameLimit} frames over budget"
            : "Slow frames over budget");

        heading.VerticalAlignment = VerticalAlignment.Center;

        var tools = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { heading, jump } };
        Grid.SetColumn(jump, 1);

        _pacingResults.Children.Add(tools);
        _pacingResults.Children.Add(table);
        return;

        static string Count(FramePacingAnalysis.Summary summary) => summary.Frames > 0 ? $"{summary.Frames:N0}" : "—";

        static string OverBudget(FramePacingAnalysis.Summary summary) => summary.Frames > 0 ? $"{summary.SlowCount:N0} ({(double)summary.SlowCount / summary.Frames:P1})" : "—";

        void JumpToSelected()
        {
            if (list.SelectedIndex is var index and >= 0 && index < worst.Length)
            {
                JumpToFrame(worst[index].Sample.Seconds);
            }
        }
    }

    private void JumpToFrame(double seconds)
    {
        foreach (var metric in _selections.Where(selection =>
                     selection.Choice.Metric is { Metric: SensorMetric.FrameTime }
                         or { Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power }
                         or { Component: SensorComponent.GpuCore, Metric: SensorMetric.Clock or SensorMetric.Temperature }
                     && (selection.Baseline is not null || selection.Comparison is not null)))
        {
            metric.Selected = true;
        }

        BuildMetricOptions();
        RebuildCharts();

        _tabs.SelectedIndex = (int)ComparisonPage.Charts;

        SetView(new(seconds - 2, seconds + 2));
        UpdateCursor(seconds);

        _plots.Children.FirstOrDefault()?.BringIntoView();
    }

    private static string FrameTime(double? value) => FormatValue(value, "ms");

    private sealed record FramePacingResult(double Budget, FramePacingAnalysis.Summary Baseline, FramePacingAnalysis.Summary Comparison);
}
