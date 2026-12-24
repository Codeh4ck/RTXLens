using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using RTXLens.App.Views.Diagnostics;
using RTXLens.Contracts.Enums;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Performance.Comparison;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow
{
    private readonly ComboBox _thresholdMetric = new() { PlaceholderText = "Choose a metric", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _thresholdDirection = new() { ItemsSource = new[] { "Above", "Below" }, SelectedIndex = 0 };
    private readonly NumericUpDown _thresholdValue = Number();
    private readonly TextBlock _thresholdUnit = Caption();
    private readonly StackPanel _thresholdResults = new() { Spacing = 6 };
    private readonly ComboBox _baselinePins = new() { PlaceholderText = "Choose a connector", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _comparisonPins = new() { PlaceholderText = "Choose a connector", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _pinResults = new() { Spacing = 6 };
    private readonly ComboBox _dipChoice = new() { PlaceholderText = "Choose an FPS drop", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _dipDetails = new() { Spacing = 6 };
    private readonly TextBlock _dipsStatus = Caption();

    private CancellationTokenSource? _analysisRequest;
    private AnalysisFrame? _lastAnalysis;

    private bool _initializingAnalysis;
    private double? _appliedThreshold;
    private bool _thresholdAbove;

    private Control CreateThresholds()
    {
        _thresholdMetric.SelectionChanged += (_, _) =>
        {
            _appliedThreshold = null;
            _thresholdValue.Value = null;
            _thresholdUnit.Text = (_thresholdMetric.SelectedItem as ThresholdMetric)?.Selection.Choice.Metric.Unit;
            _thresholdUnit.IsVisible = !string.IsNullOrEmpty(_thresholdUnit.Text);

            QueueAnalysis();
        };

        var apply = ActionButton("Compare threshold", "wireview-apply", () =>
        {
            _appliedThreshold = _thresholdValue.Value is { } limit ? (double)limit : null;
            _thresholdAbove = _thresholdDirection.SelectedIndex == 0;

            QueueAnalysis();
        });

        _thresholdMetric.Width = 220;
        _thresholdDirection.Width = 96;
        _thresholdValue.Width = 105;
        _thresholdUnit.IsVisible = false;
        _thresholdUnit.VerticalAlignment = VerticalAlignment.Center;

        var limitInput = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto"),
            ColumnSpacing = 6,
            Children = { _thresholdValue, _thresholdUnit }
        };

        Grid.SetColumn(_thresholdUnit, 1);

        var limitField = Labeled("Threshold", limitInput);
        AutomationProperties.SetName(_thresholdValue, "Threshold");

        apply.VerticalAlignment = VerticalAlignment.Bottom;

        BindTo(apply, MinHeightProperty, _thresholdValue, "Bounds.Height");

        var inputs = Wrap(Labeled("Metric", _thresholdMetric), Labeled("Condition", _thresholdDirection), limitField, apply);
        inputs.ItemSpacing = 10;
        inputs.LineSpacing = 8;

        var body = new StackPanel { Spacing = 10, Children = { inputs, _thresholdResults } };
        return ToolSection("Time beyond threshold", body);
    }

    private Control CreatePins()
    {
        _baselinePins.SelectionChanged += (_, _) =>
        {
            if (!_initializingAnalysis && _baselinePins.SelectedItem is RecordingComparison.PinConnector first &&
                _comparisonPins.Items.OfType<RecordingComparison.PinConnector>()
                    .Where(other => RecordingComparison.SameSource(first.Pins[0].Trace, other.Pins[0].Trace)).ToArray() is [var matched])
            {
                _comparisonPins.SelectedItem = matched;
            }

            QueueAnalysis();
        };

        _comparisonPins.SelectionChanged += (_, _) => QueueAnalysis();

        var body = new StackPanel
        {
            Spacing = 10,
            Children = { Columns(Labeled("Baseline connector", _baselinePins), Labeled("Comparison connector", _comparisonPins)), _pinResults }
        };

        return ToolSection("Pin current comparison", body);
    }

    private Control CreateDips()
    {
        _dipChoice.SelectionChanged += (_, _) => ShowDip(_dipChoice.SelectedItem as DipChoice);

        return ToolSection("Largest sampled FPS drops", new StackPanel
        {
            Spacing = 10,
            Children =
            {
                _dipsStatus,
                Labeled("FPS drop", _dipChoice),
                Wrap(ActionButton("Jump to chart", "chart-fit", JumpToDip)),
                _dipDetails
            }
        });
    }

    private static Control ToolSection(string title, Control body)
    {
        var section = DashboardSection(title, null, body);
        section.Margin = new Thickness(0, 8, PageScrollbarGutter, 0);

        return section;
    }

    private void SetUpAnalysisTools()
    {
        if (_runs is not { } runs)
        {
            return;
        }

        _initializingAnalysis = true;
        try
        {
            var metrics = _selections
                .Where(item => item.Choice is { CanPair: true, Metric.CanSubtract: true })
                .Select(item => new ThresholdMetric(item))
                .ToArray();

            _thresholdMetric.ItemsSource = metrics;
            _thresholdMetric.SelectedItem = metrics.FirstOrDefault(item => item.Selection.Choice.Name == "GPU board power") ?? metrics.FirstOrDefault();

            var baselinePins = RecordingComparison.PinConnectors(runs.Baseline);
            var comparisonPins = RecordingComparison.PinConnectors(runs.Comparison);

            _baselinePins.ItemsSource = baselinePins;
            _comparisonPins.ItemsSource = comparisonPins;
            _baselinePins.SelectedIndex = baselinePins.Length == 1 ? 0 : -1;
            _comparisonPins.SelectedIndex = comparisonPins.Length == 1 ? 0 : -1;

            var pairs = (from left in baselinePins
                         from right in comparisonPins
                         where RecordingComparison.SameSource(left.Pins[0].Trace, right.Pins[0].Trace)
                         select (left, right)).Take(2).ToArray();

            if (pairs is [var pair])
            {
                _baselinePins.SelectedItem = pair.left;
                _comparisonPins.SelectedItem = pair.right;
            }

            _lastAnalysis = null;
            _dipChoice.ItemsSource = Array.Empty<DipChoice>();
        }
        finally
        {
            _initializingAnalysis = false;
        }
    }

    private void QueueAnalysis()
    {
        if (!_closed && !_initializingAnalysis && _runs is not null)
        {
            _analysisRequest?.Cancel();
            _ = AnalyzeAsync();
        }
    }

    private async Task AnalyzeAsync()
    {
        var runs = _runs!;
        var baselineName = _baseline.Name;
        var comparisonName = _comparison.Name;
        var range = _range;
        var frameBudget = _pacingBudget.Milliseconds;
        var tab = (ComparisonPage)_tabs.SelectedIndex;

        var pairs = _selections
            .Where(item => item is { Paired: true, Choice.Metric.CanSubtract: true })
            .Select(item =>
            {
                var (left, right) = Signals(item);
                return new Pair(item.Choice.Name, item.Choice.Metric, left!, right!, item.Selected);
            })
            .ToArray();

        var fps = pairs.FirstOrDefault(pair => pair.Metric.Metric == SensorMetric.FrameRate);
        var boardPower = pairs.FirstOrDefault(pair => pair.Metric is { Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power });
        var thresholdKey = (_thresholdMetric.SelectedItem as ThresholdMetric)?.Selection.Choice.Metric;
        var thresholdPair = pairs.FirstOrDefault(pair => pair.Metric == thresholdKey);
        var threshold = _appliedThreshold;
        var above = _thresholdAbove;
        var baselinePins = _baselinePins.SelectedItem as RecordingComparison.PinConnector;
        var comparisonPins = _comparisonPins.SelectedItem as RecordingComparison.PinConnector;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _analysisRequest = request;

        var token = request.Token;

        try
        {
            var result = await Task.Run(() =>
            {
                var rows = new List<ResultRow>();
                ResultRow? thresholdRow = null;
                ComparisonAnalysis.Pins? pins = null;
                DipChoice[] dips = [];
                FramePacingResult? pacing = null;

                switch (tab)
                {
                    case ComparisonPage.Thresholds when thresholdPair is not null && threshold is { } limit:
                        var time = ComparisonAnalysis.TimeBeyond(thresholdPair.Left, thresholdPair.Right, range, limit, above, token);
                        thresholdRow = new($"Time {(above ? "above" : "below")} {FormatValue(limit, thresholdPair.Metric.Unit)}", "s", time);
                        break;
                    case ComparisonPage.Pins when baselinePins is not null && comparisonPins is not null:
                        pins = ComparisonAnalysis.MeasurePins(baselinePins, runs.BaselineAnchor, comparisonPins, runs.ComparisonAnchor, range, token);
                        break;
                    case ComparisonPage.FpsDips:
                        dips = [.. RunDips(runs.Baseline, runs.BaselineAnchor, true), .. RunDips(runs.Comparison, runs.ComparisonAnchor, false)];
                        break;
                    case ComparisonPage.FramePacing:
                        pacing = new(frameBudget,
                            MeasurePacing(runs.Baseline, runs.BaselineAnchor, range, frameBudget, token),
                            MeasurePacing(runs.Comparison, runs.ComparisonAnchor, range, frameBudget, token));
                        break;
                    case ComparisonPage.Charts or ComparisonPage.Summary:
                        foreach (var pair in pairs.Where(pair => pair.Selected || ReferenceEquals(pair, boardPower)))
                        {
                            var stats = ComparisonAnalysis.Measure(pair.Left, pair.Right, range, token);
                            if (pair.Selected)
                            {
                                var peak = pair.Metric is { Component: SensorComponent.GpuCore, Metric: SensorMetric.Temperature };
                                rows.Add(new($"{(peak ? "Peak" : "Average")} {pair.Name}", pair.Metric.Unit, peak ? stats.Peak : stats.Average));
                            }

                            if (ReferenceEquals(pair, boardPower))
                            {
                                rows.Add(new("GPU board energy used", "Wh", stats.Integral with
                                {
                                    Baseline = stats.Integral.Baseline / 3600,
                                    Comparison = stats.Integral.Comparison / 3600
                                }));
                            }
                        }

                        if (fps is not null && boardPower is not null)
                        {
                            rows.Add(new("Frame rate per watt", "FPS/W", ComparisonAnalysis.Efficiency(fps.Left, fps.Right,
                                boardPower.Left, boardPower.Right, range, token)));
                        }
                        break;
                }

                return new AnalysisFrame(tab, [.. rows], thresholdRow, pins, dips, pacing);
            }, token);

            if (!token.IsCancellationRequested)
            {
                _lastAnalysis = result;
                RenderAnalysis(result);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_analysisRequest, request))
            {
                _analysisRequest = null;
            }
        }

        return;

        IEnumerable<DipChoice> RunDips(PerformanceChartFrame frame, double anchor, bool baseline)
        {
            if (frame.Series.FirstOrDefault(item => item.Trace.Identity.Metric == SensorMetric.FrameRate) is { } series)
            {
                foreach (var dip in ComparisonAnalysis.FindDips(new(series, anchor), range, token))
                {
                    yield return new(baseline, baseline ? baselineName : comparisonName, dip);
                }
            }
        }
    }

    private void RenderAnalysis(AnalysisFrame result)
    {
        switch (result.Page)
        {
            case ComparisonPage.Thresholds:
                _thresholdResults.Children.Clear();

                if (result.Threshold is { } threshold)
                {
                    ShowTable(_thresholdResults, [threshold]);
                }
                else
                {
                    _thresholdResults.Children.Add(Caption("Choose a metric with paired sources, enter a limit, and select Compare threshold."));
                }
                break;
            case ComparisonPage.Pins:
                _pinResults.Children.Clear();

                if (result.Pins is { } pins)
                {
                    RenderPinComparison(pins);
                }
                else
                {
                    _pinResults.Children.Add(Caption("Choose a connector from each run. Both recordings need pin current readings."));
                }
                break;
            case ComparisonPage.FpsDips:
                var selected = _dipChoice.SelectedItem as DipChoice;
                var options = result.Dips.Select(item => item with { Label = item.Baseline ? _baseline.Name : _comparison.Name }).ToArray();

                _dipChoice.ItemsSource = options;
                _dipChoice.SelectedItem = options
                                              .FirstOrDefault(item =>
                                                  selected is not null && item.Baseline == selected.Baseline && item.Dip == selected.Dip)
                                          ?? options.FirstOrDefault();

                _dipsStatus.Text = options.Length == 0 ? "No measured FPS drops in the selected range."
                    : "Drops between consecutive measured FPS samples in the selected range.";
                break;
            case ComparisonPage.FramePacing when result.Pacing is { } pacing:
                RenderPacing(pacing);
                break;
            case ComparisonPage.Charts or ComparisonPage.Summary:
                _overview.Text = _range.Duration > 0
                    ? $"Selected range  {PreciseTime(_range.Start)} to {PreciseTime(_range.End)}"
                    : "Choose a shared time range.";

                _summary.Children.Clear();

                _summary.Children.Add(Caption(_range.Duration > 0
                    ? $"{PreciseTime(_range.Start)} to {PreciseTime(_range.End)}  ·  Δ {_comparison.Name} − {_baseline.Name}"
                    : "Choose a time range with readings from both runs."));

                if (result.Rows.Length > 0)
                {
                    ShowTable(_summary, result.Rows);
                }
                else
                {
                    _summary.Children.Add(Caption("Select metrics with paired readings to see the summary."));
                }

                break;
        }
    }

    private void ShowTable(StackPanel target, IEnumerable<ResultRow> rows)
    {
        var readings = new List<string[]>();
        foreach (var (label, unit, values) in rows)
        {
            var delta = values.Comparison - values.Baseline;
            var percentage = values.Baseline is { } baseline && baseline != 0 && delta is { } difference ? difference / Math.Abs(baseline) * 100 : (double?)null;
            var coverage = _range.Duration > 0 ? Math.Clamp(values.CoveredSeconds / _range.Duration, 0, 1) : 0;
            var deltaText = FormatDelta(delta, unit);

            if (percentage is { } percent && double.IsFinite(percent))
            {
                deltaText += $" ({FormatDelta(percent, "%")})";
            }

            readings.Add([label, FormatValue(values.Baseline, unit), FormatValue(values.Comparison, unit), deltaText, $"{coverage:P0} · {values.CoveredSeconds:0.##} s"]);
        }

        target.Children.Add(AnalysisTable(["Metric", _baseline.Name, _comparison.Name, "Difference", "Shared data"], "1.5*,*,*,1.2*,*", readings));
    }

    private static Control AnalysisTable(string[] headings, string widths, IReadOnlyList<string[]> rows) => AnalysisTable(headings, widths, rows, out _);

    private static Control AnalysisTable(string[] headings, string widths, IReadOnlyList<string[]> rows, out ListBox body)
    {
        var header = new Border { Classes = { "event-header" }, Child = Row(headings, FontWeight.SemiBold) };

        body = new ListBox
        {
            Classes = { "event-rows" },
            ItemsSource = rows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
            ItemTemplate = new FuncDataTemplate<string[]>((values, _) => values is null ? null : Row(values, FontWeight.Normal))
        };

        ScrollViewer.SetVerticalScrollBarVisibility(body, ScrollBarVisibility.Disabled);
        return WarningVisuals.TableFrame(new StackPanel { Children = { header, body } });

        Grid Row(string[] values, FontWeight weight)
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(widths),
                ColumnSpacing = 8,
                Margin = new Thickness(12, 0),
                MinHeight = 40
            };

            for (var index = 0; index < values.Length; index++)
            {
                var cell = new TextBlock
                {
                    Text = values[index],
                    FontWeight = weight,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };

                ToolTip.SetTip(cell, values[index]);
                Grid.SetColumn(cell, index);

                grid.Children.Add(cell);
            }

            return grid;
        }
    }

    private void ShowDip(DipChoice? choice)
    {
        _dipDetails.Children.Clear();

        if (choice is null || _runs is not { } runs)
        {
            return;
        }

        var time = choice.Dip.Time;
        _dipDetails.Children.Add(Caption($"{choice.Label}  ·  {PreciseTime(time)}  ·  {choice.Dip.Before:0.##} → {choice.Dip.After:0.##} FPS"));

        var frame = choice.Baseline ? runs.Baseline : runs.Comparison;
        var anchor = choice.Baseline ? runs.BaselineAnchor : runs.ComparisonAnchor;
        var readings = new List<string[]>();

        foreach (var series in frame.Series.Where(series => IsDipContext(series.Trace)))
        {
            var trace = series.Trace;

            if (new ComparisonSignal(series, anchor).ValueAt(time) is not { } value || (trace.Identity.Metric == SensorMetric.ActiveClockReasons && Math.Abs(value - 1) > 0.001))
            {
                continue;
            }

            var source = trace.Source;
            if (frame.Series.Any(other => !ReferenceEquals(other, series) && other.Trace.Source == source && other.Trace.Identity.DeviceId != trace.DeviceId))
            {
                source += $" · {trace.DeviceId}";
            }

            readings.Add([ComparisonMetric.Name(trace), source, trace.FormatValue(value)]);
        }

        _dipDetails.Children.Add(readings.Count > 0
            ? AnalysisTable(["Metric", "Source", "Reading"], "1.5*,1.1*,*", readings)
            : Caption("No GPU context was recorded at this time."));
    }

    private void JumpToDip()
    {
        if (_dipChoice.SelectedItem is not DipChoice choice)
        {
            return;
        }

        if (_selections.FirstOrDefault(item => item.Choice.Metric.Metric == SensorMetric.FrameRate) is { Selected: false } fps)
        {
            fps.Selected = true;

            BuildMetricOptions();
            RebuildCharts();
        }

        _tabs.SelectedIndex = (int)ComparisonPage.Charts;

        SetView(new(choice.Dip.Time - 5, choice.Dip.Time + 5));
        UpdateCursor(choice.Dip.Time);
    }

    private static bool IsDipContext(PerformanceTrace trace) => trace.Identity is
        { Metric: SensorMetric.Clock or SensorMetric.EnforcedPowerLimit or SensorMetric.ActiveClockReasons }
        or { Component: SensorComponent.GpuBoard, Metric: SensorMetric.Power }
        or { Component: SensorComponent.GpuCore or SensorComponent.GpuMemory or SensorComponent.GpuHotspot, Metric: SensorMetric.Temperature };

    private static string FormatValue(double? value, string unit) => value is { } number && double.IsFinite(number)
        ? $"{number:0.##} {unit}".TrimEnd() : "—";

    private sealed record ThresholdMetric(MetricSelection Selection)
    {
        public override string ToString() => Selection.Choice.Name;
    }

    private sealed record DipChoice(bool Baseline, string Label, ComparisonAnalysis.Dip Dip)
    {
        public override string ToString() => $"{Label} · {PreciseTime(Dip.Time)} · drop of {Dip.Drop:0.##} FPS";
    }

    private sealed record Pair(string Name, ComparisonMetric Metric, ComparisonSignal Left, ComparisonSignal Right, bool Selected);
    private sealed record ResultRow(string Label, string Unit, ComparisonAnalysis.PairValues Values);
    private sealed record AnalysisFrame(ComparisonPage Page, ResultRow[] Rows, ResultRow? Threshold, ComparisonAnalysis.Pins? Pins,
        DipChoice[] Dips, FramePacingResult? Pacing);
}
