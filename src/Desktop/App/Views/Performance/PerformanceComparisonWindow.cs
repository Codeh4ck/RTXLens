using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using RTXLens.App.Views.Shell;
using RTXLens.Contracts.Enums;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Performance.Comparison;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow : LensWindow
{
    private readonly PerformanceRecorder _recorder;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly RunSlot _baseline = new("Baseline");
    private readonly RunSlot _comparison = new("Comparison");
    private readonly ContentControl _rangeAlert = Alert();
    private readonly TextBlock _rangeStatus = Caption();
    private readonly StackPanel _metrics = new() { Spacing = 6 };
    private readonly StackPanel _plots = new() { Spacing = 12 };
    private readonly StackPanel _summary = new() { Spacing = 6 };
    private readonly TextBlock _overview = Caption();
    private readonly ContentControl _anchorFeedback = Alert();
    private readonly NumericUpDown _baselineAnchor = Number();
    private readonly NumericUpDown _comparisonAnchor = Number();
    private readonly NumericUpDown _rangeStart = Number();
    private readonly NumericUpDown _rangeEnd = Number();
    private readonly ComboBox _savedRanges = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose a range" };
    private readonly TextBox _rangeName = new() { PlaceholderText = "Range name", MaxLength = 40 };
    private readonly List<NamedRange> _ranges = [];
    private readonly List<MetricSelection> _selections = [];
    private readonly Button _swap;
    private readonly TabControl _tabs;
    private readonly Grid _comparisonBody;

    private RecordingComparison? _runs;
    private ComparisonInterval _range;
    private bool _changingRanges;
    private bool _closed;

    public PerformanceComparisonWindow(PerformanceRecorder recorder)
    {
        _recorder = recorder;
        Title = "RTX Lens - Compare recordings";
        Width = 1280;
        Height = 880;
        MinWidth = 920;
        MinHeight = 660;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _swap = ActionButton("Swap runs", "chart-compare", SwapRuns);
        _swap.IsEnabled = false;

        AutomationProperties.SetName(_baseline.Label, "Baseline label");
        AutomationProperties.SetName(_comparison.Label, "Comparison label");

        _baseline.Label.TextChanged += (_, _) => NamesChanged();
        _comparison.Label.TextChanged += (_, _) => NamesChanged();

        var runs = Columns(RunCard(_baseline), RunCard(_comparison));
        var heading = new DockPanel { LastChildFill = true };

        DockPanel.SetDock(_swap, Dock.Right);

        heading.Children.Add(_swap);
        heading.Children.Add(new TextBlock { Text = "Compare recordings", Classes = { "heading" }, VerticalAlignment = VerticalAlignment.Center });

        AddHandler(KeyDownEvent, OnAlignmentShortcut, RoutingStrategies.Tunnel);

        AutomationProperties.SetName(_savedRanges, "Named ranges");

        _savedRanges.SelectionChanged += (_, _) =>
        {
            if (!_changingRanges && _savedRanges.SelectedItem is NamedRange named)
            {
                _rangeName.Text = named.Name;

                SetRange(named.Range);
                SetView(named.Range);
            }
        };

        var options = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                CreateAlignmentMenu(),
                DashboardSection("Metrics", null, _metrics)
            }
        };

        var chartTools = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                Wrap(ActionButton("Fit recordings", "chart-fit", () => SetView(null)),
                    ActionButton("Zoom to range", "chart-zoom-in", () => SetView(_range))),
                _overview,
                _anchorFeedback
            }
        };

        var charts = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, PageScrollbarGutter, 0), Children = { chartTools, _plots } };

        _tabs = new TabControl
        {
            Theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabStripTheme")!,
            ItemsSource = new[]
            {
                Tab("Charts", Scroll(charts)),
                Tab("Summary", Scroll(ToolSection("Range summary", _summary))),
                Tab("Thresholds", Scroll(CreateThresholds())),
                Tab("Pins", Scroll(CreatePins())),
                Tab("FPS dips", Scroll(CreateDips())),
                Tab("Frame pacing", Scroll(CreateFramePacing()))
            },
            SelectedIndex = (int)ComparisonPage.Charts
        };

        _tabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, _tabs))
            {
                QueueAnalysis();
            }
        };

        _comparisonBody = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), ColumnSpacing = 10, IsVisible = false };

        _comparisonBody.Children.Add(Scroll(options));
        Grid.SetColumn(_tabs, 1);
        _comparisonBody.Children.Add(_tabs);

        var root = new Grid
        {
            Margin = new Thickness(18),
            RowSpacing = 10,
            RowDefinitions = new RowDefinitions("Auto,Auto,*")
        };

        root.Children.Add(heading);

        Grid.SetRow(runs, 1);
        root.Children.Add(runs);

        Grid.SetRow(_comparisonBody, 2);
        root.Children.Add(_comparisonBody);

        var empty = DashboardSection("Choose two recordings", "chart-compare",
            Caption("Load a recording into each slot to compare the same metrics across both runs."));

        Grid.SetRow(empty, 2);
        root.Children.Add(empty);

        _comparisonBody.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
            {
                empty.IsVisible = !_comparisonBody.IsVisible;
            }
        };

        Body = root;

        ActualThemeVariantChanged += (_, _) => NamesChanged();

        Closed += (_, _) =>
        {
            _closed = true;

            _lifetime.Cancel();
            CancelWork();

            _lifetime.Dispose();
        };
    }

    private Control RunCard(RunSlot slot)
    {
        var buttons = Wrap(
            ActionButton("Open file", "folder-action", () => PickFileAsync(slot)),
            ActionButton("Use open recording", "recording-use", () => LoadAsync(slot, "Open Performance Chart recording",
                () => Task.Run(_recorder.CompletedSession))));

        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        actions.Children.Add(slot.Label);

        Grid.SetColumn(buttons, 1);
        actions.Children.Add(buttons);

        AutomationProperties.SetName(slot.Gpu, $"{slot.DefaultName} GPU");
        slot.Gpu.SelectionChanged += (_, _) =>
        {
            if (_updatingGpus)
            {
                return;
            }

            if (slot == _baseline && slot.Gpu.SelectedItem is GpuChoice { Id: { } id })
            {
                _updatingGpus = true;
                _comparison.Match(id);
                _updatingGpus = false;
            }

            ConfigureRuns(reset: false);
        };

        var content = new StackPanel { Spacing = 6, Children = { actions, slot.Gpu, slot.Info, slot.Alert } };
        var icon = ReferenceEquals(slot, _baseline) ? "recording-baseline" : "recording-comparison";

        return DashboardSection(slot.DefaultName, icon, content);
    }

    private Control CreateAlignmentMenu()
    {
        var rangePresets = Columns(
            AlignedButton(_rangeEnd, RangePreset("Visible", "Use visible range", UseVisibleRange), 3),
            AlignedButton(_rangeEnd, RangePreset("Overlap", "Use overlap", UseOverlap), 3));

        rangePresets.ColumnSpacing = 5;

        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                AlignmentGroup("Anchors", _rangeStatus,
                    FieldActions(
                        Labeled("Baseline (s)", _baselineAnchor), Labeled("Comparison (s)", _comparisonAnchor),
                        AlignedButton(_baselineAnchor, ActionButton("Align", "wireview-apply", ApplyAlignment)),
                        AlignedButton(_comparisonAnchor, CompactAction("Reset", "Reset alignment", "chart-start", () => Align(0, 0)))),
                    Caption("Hover a plot and press Ctrl+1 for Baseline or Ctrl+2 for Comparison.")),

                AlignmentGroup("Analysis range",
                    FieldActions(
                        Labeled("Range start (s)", _rangeStart), Labeled("Range end (s)", _rangeEnd),
                        AlignedButton(_rangeStart, CompactAction("Apply", "Apply range", "wireview-apply", ApplyRange)),
                        rangePresets),
                    _rangeAlert),

                AlignmentGroup("Named ranges", _savedRanges, _rangeName,
                    Columns(
                        AlignedButton(_rangeName, CompactAction("Save", "Save range", "chart-export", SaveRange)),
                        AlignedButton(_rangeName, CompactAction("Remove", "Remove range", "chart-clear", RemoveRange))))
            }
        };

        var title = new TextBlock { Text = "Alignment and range", VerticalAlignment = VerticalAlignment.Center };

        var help = IconButton("Comparison and alignment help", "info-action", () => CreateComparisonGuide().ShowDialog(this));
        help.Width = help.Height = 26;
        help.MinWidth = help.MinHeight = 0;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { title, help } };
        Grid.SetColumn(help, 1);

        var expander = new Expander
        {
            Header = header,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };

        AutomationProperties.SetName(expander, title.Text);

        expander.Styles.Add(new Style(selector => selector.OfType<Expander>().Template().OfType<ToggleButton>().Name("ExpanderHeader"))
        {
            Setters = { new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) }
        });

        return expander;

        static Control AlignmentGroup(string title, params Control[] children)
        {
            var group = new StackPanel { Spacing = 7 };
            group.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold });

            foreach (var child in children)
            {
                group.Children.Add(child);
            }

            return new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
                Padding = new Thickness(0, 8, 0, 0),
                Child = group
            };
        }

        static Grid FieldActions(Control leftField, Control rightField, Button leftAction, Control rightAction)
        {
            var grid = Columns(leftField, rightField);

            grid.RowDefinitions = new RowDefinitions("Auto,Auto");
            grid.RowSpacing = 7;

            Grid.SetRow(leftAction, 1);
            Grid.SetRow(rightAction, 1);
            Grid.SetColumn(rightAction, 1);

            grid.Children.Add(leftAction);
            grid.Children.Add(rightAction);

            return grid;
        }

        static Button AlignedButton(Control input, Button button, double horizontalPadding = 7)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Padding = new Thickness(horizontalPadding, 5);

            BindTo(button, MinHeightProperty, input, "Bounds.Height");

            return button;
        }

        static Button CompactAction(string text, string name, string icon, Action apply)
        {
            var button = ActionButton(text, icon, apply);

            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);

            return button;
        }

        static Button RangePreset(string text, string name, Action apply)
        {
            var button = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => apply();

            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);

            return button;
        }
    }

    private async Task PickFileAsync(RunSlot slot)
    {
        if (slot.Loading)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"Open {slot.DefaultName.ToLowerInvariant()} recording",
            FileTypeFilter = [new FilePickerFileType("RTX Lens recordings") { Patterns = ["*.json", "*.rtxlens-recording", "*.html"] }]
        });

        if (_closed || files.Count == 0)
        {
            return;
        }

        var file = files[0];

        await LoadAsync(slot, file.Name, async () =>
        {
            var token = _lifetime.Token;

            await using var stream = await file.OpenReadAsync();
            return await Task.Run(() => PerformanceRecordingFile.ReadAsync(stream, token), token);
        });
    }

    internal Task LoadRecordingAsync(bool baseline, string name, Func<Task<PerformanceChartFrame>> load) => LoadAsync(baseline ? _baseline : _comparison, name, load);

    private async Task LoadAsync(RunSlot slot, string name, Func<Task<PerformanceChartFrame>> load)
    {
        if (slot.Loading || _closed)
        {
            return;
        }

        slot.Loading = true;
        slot.ShowInfo();

        UpdateSwap();
        SetAlert(slot.Alert, null);

        try
        {
            var recording = await load();
            if (_closed)
            {
                return;
            }

            slot.Recording = recording;

            _updatingGpus = true;
            slot.PopulateGpus();

            var common = _baseline.GpuIds.Intersect(_comparison.GpuIds).FirstOrDefault();
            if (common is not null)
            {
                _baseline.Match(common);
                _comparison.Match(common);
            }

            _updatingGpus = false;
            slot.FileName = name;

            ConfigureRuns(reset: true);
        }
        catch (OperationCanceledException) when (_closed)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (!_closed)
            {
                SetAlert(slot.Alert, error.Message, "warning");
            }
        }
        finally
        {
            slot.Loading = false;
            if (!_closed)
            {
                slot.ShowInfo();
                UpdateSwap();
            }
        }
    }

    private void UpdateSwap() => _swap.IsEnabled = _baseline.Recording is not null && _comparison.Recording is not null
        && !_baseline.Loading && !_comparison.Loading;

    private void SwapRuns()
    {
        if (!_swap.IsEnabled)
        {
            return;
        }

        var priorChoices = _selections.ToDictionary(item => item.Choice.Metric);
        var left = _baseline.SelectedGpu;
        var right = _comparison.SelectedGpu;

        (_baseline.Recording, _comparison.Recording) = (_comparison.Recording, _baseline.Recording);
        _updatingGpus = true;

        _baseline.PopulateGpus(right);
        _comparison.PopulateGpus(left);

        _updatingGpus = false;
        (_baseline.FileName, _comparison.FileName) = (_comparison.FileName, _baseline.FileName);
        (_baseline.Anchor, _comparison.Anchor) = (_comparison.Anchor, _baseline.Anchor);

        var baselineLabel = _baseline.Name;
        var comparisonLabel = _comparison.Name;

        _baseline.Label.Text = comparisonLabel == _comparison.DefaultName ? _baseline.DefaultName : comparisonLabel;
        _comparison.Label.Text = baselineLabel == _baseline.DefaultName ? _comparison.DefaultName : baselineLabel;

        SetAlert(_baseline.Alert, null);
        SetAlert(_comparison.Alert, null);

        _baseline.ShowInfo();
        _comparison.ShowInfo();

        ConfigureRuns(reset: false, priorChoices);
    }

    private void ConfigureRuns(bool reset, Dictionary<ComparisonMetric, MetricSelection>? swapped = null)
    {
        if (_baseline.Recording is not { } baseline || _comparison.Recording is not { } comparison)
        {
            return;
        }

        if (reset)
        {
            _baseline.Anchor = _comparison.Anchor = 0;
        }

        _runs = new(RecordingComparison.ForGpu(baseline, _baseline.SelectedGpu),
            RecordingComparison.ForGpu(comparison, _comparison.SelectedGpu), _baseline.Anchor, _comparison.Anchor);

        _comparisonBody.IsVisible = true;
        _baselineAnchor.Maximum = (decimal)baseline.DurationSeconds;
        _comparisonAnchor.Maximum = (decimal)comparison.DurationSeconds;
        _baselineAnchor.Minimum = _comparisonAnchor.Minimum = 0;
        _baselineAnchor.Value = (decimal)_baseline.Anchor;
        _comparisonAnchor.Value = (decimal)_comparison.Anchor;

        if (reset)
        {
            _ranges.Clear();
            UpdateSavedRanges();

            _rangeName.Text = "";
            _view = null;
            _cursor = null;
            _hoverChart = null;

            SetAlert(_anchorFeedback, null);
        }

        _selections.Clear();

        var choices = _runs.Metrics();

        foreach (var choice in choices)
        {
            var selection = new MetricSelection(choice);
            if (swapped?.GetValueOrDefault(choice.Metric) is { } previous)
            {
                selection.Baseline = previous.Comparison;
                selection.Comparison = previous.Baseline;
                selection.Selected = previous.Selected;
                selection.Difference = previous.Difference;
            }
            else
            {
                selection.Selected = choice.Metric.Metric == SensorMetric.FrameTime || (choice.CanPair &&
                                                                                        (choice.Metric.Metric == SensorMetric.FrameRate
                                                                                         || choice.Name is "GPU board power" or "Core temperature"));
            }

            _selections.Add(selection);
        }

        if (!_selections.Any(item => item.Selected) && swapped is null)
        {
            var first = _selections.FirstOrDefault(item => item.Paired) ?? _selections.FirstOrDefault();
            first?.Selected = true;
        }

        BuildMetricOptions();
        SetUpAnalysisTools();

        if (reset)
        {
            _range = _runs.Overlap;
        }

        UpdateRangeControls();
        RebuildCharts();
        QueueAnalysis();
    }

    private void ApplyAlignment()
    {
        if (_baselineAnchor.Value is { } baseline && _comparisonAnchor.Value is { } comparison)
        {
            Align((double)baseline, (double)comparison);
        }
    }

    private void OnAlignmentShortcut(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.Control || args.Key is not (Key.D1 or Key.D2) || _hoverChart?.HoveredTime is not { } cursor)
        {
            return;
        }

        args.Handled = true;

        var slot = args.Key == Key.D1 ? _baseline : _comparison;
        var time = cursor + slot.Anchor;

        if (slot.Recording is not { } recording || time < 0 || time > recording.DurationSeconds)
        {
            SetAlert(_anchorFeedback, $"The pointer is outside the {slot.Name} recording.", "warning");
            return;
        }

        if (ReferenceEquals(slot, _baseline))
        {
            Align(time, _comparison.Anchor);
        }
        else
        {
            Align(_baseline.Anchor, time);
        }

        SetAlert(_anchorFeedback, $"{slot.Name} anchor set to {PreciseTime(time)}.", "success");
    }

    private void Align(double baseline, double comparison)
    {
        if (_runs is not { } runs || (Math.Abs(runs.BaselineAnchor - baseline) < 0.001 && Math.Abs(runs.ComparisonAnchor - comparison) < 0.001))
        {
            return;
        }

        _baseline.Anchor = baseline;
        _comparison.Anchor = comparison;

        _runs = runs with { BaselineAnchor = baseline, ComparisonAnchor = comparison };

        _baselineAnchor.Value = (decimal)baseline;
        _comparisonAnchor.Value = (decimal)comparison;


        var shift = runs.BaselineAnchor - baseline;
        for (var index = 0; index < _ranges.Count; index++)
        {
            var named = _ranges[index];
            _ranges[index] = named with { Range = new(named.Range.Start + shift, named.Range.End + shift) };
        }

        UpdateSavedRanges();
        SetAlert(_anchorFeedback, null);

        _range = _runs.Overlap;

        SetView(null);
        SetRange(_range);

        var hovered = _hoverChart;
        UpdateCursor(hovered?.HoveredTime, hovered);
    }

    private void ApplyRange()
    {
        if (_rangeStart.Value is { } start && _rangeEnd.Value is { } end && end > start)
        {
            SetRange(new((double)start, (double)end));
        }
        else
        {
            SetAlert(_rangeAlert, "Enter a range with the end later than the start.", "warning");
        }
    }

    private void UseVisibleRange()
    {
        if (_runs is { } comparison)
        {
            SetRange(_view ?? comparison.Extent);
        }
    }

    private void UseOverlap()
    {
        if (_runs is { } comparison)
        {
            SetRange(comparison.Overlap);
        }
    }

    private void SetRange(ComparisonInterval range)
    {
        if (_runs is not { } runs)
        {
            return;
        }

        _range = range.Intersect(runs.Extent);
        if (_savedRanges.SelectedItem is NamedRange named && named.Range != _range)
        {
            _savedRanges.SelectedIndex = -1;
        }

        UpdateRangeControls();
        UpdateGuides();
        QueueAnalysis();
    }

    private void UpdateRangeControls()
    {
        if (_runs is not { } runs)
        {
            return;
        }

        var extent = runs.Extent;
        var overlap = runs.Overlap;

        _rangeStart.Maximum = _rangeEnd.Maximum = (decimal)extent.End;
        _rangeStart.Minimum = _rangeEnd.Minimum = (decimal)extent.Start;

        _rangeStart.Value = (decimal)Math.Clamp(_range.Start, extent.Start, extent.End);
        _rangeEnd.Value = (decimal)Math.Clamp(_range.End, extent.Start, extent.End);

        _rangeStatus.Text = overlap.Duration > 0
            ? $"Overlap  {FormatTime(overlap.Start)} to {FormatTime(overlap.End)}"
            : "No shared time at this alignment.";

        SetAlert(_rangeAlert, _range.Intersect(overlap).Duration == 0 ? "Choose an interval where the recordings overlap." : null, "info");
    }

    private void SaveRange()
    {
        var name = _rangeName.Text?.Trim();
        if (string.IsNullOrEmpty(name) || _range.Duration == 0)
        {
            SetAlert(_rangeAlert, "Enter a name and apply a range before saving.", "info");
            return;
        }

        _ranges.RemoveAll(item => string.Equals(item.Name, name, StringComparison.CurrentCultureIgnoreCase));

        var named = new NamedRange(name, _range);
        _ranges.Add(named);

        UpdateSavedRanges(named);
        SetAlert(_rangeAlert, null);
    }

    private void RemoveRange()
    {
        if (_savedRanges.SelectedItem is NamedRange selected)
        {
            _ranges.Remove(selected);
            UpdateSavedRanges();

            _rangeName.Text = "";
        }
    }

    private void UpdateSavedRanges(NamedRange? selected = null)
    {
        _changingRanges = true;
        _savedRanges.ItemsSource = _ranges.ToArray();
        _savedRanges.SelectedItem = selected;
        _changingRanges = false;
    }

    private void BuildMetricOptions()
    {
        _metrics.Children.Clear();

        foreach (var category in _selections
                     .GroupBy(item => item.Choice.CanPair ? item.Choice.Category : "Only in one recording")
                     .OrderBy(group => group.Key switch { "GPU metrics" => 0, "Frame rate" => 1, "Only in one recording" => 3, _ => 2 })
                     .ThenBy(group => group.Key, StringComparer.Ordinal))
        {
            var options = new StackPanel { Spacing = 6 };

            foreach (var item in category)
            {
                var check = new CheckBox { Content = item.Choice.Name, IsChecked = item.Selected };

                check.IsCheckedChanged += (_, _) =>
                {
                    item.Selected = check.IsChecked == true;

                    RebuildCharts();
                    QueueAnalysis();
                };

                options.Children.Add(check);

                if (item.Choice.Baseline.Length > 1 || item.Choice.Comparison.Length > 1 || (item.Choice.CanPair && !item.Paired))
                {
                    var pair = new StackPanel { Spacing = 4 };
                    var left = TraceChoices(item.Choice.Baseline, item.Baseline);
                    var right = TraceChoices(item.Choice.Comparison, item.Comparison);

                    left.SelectionChanged += (_, _) =>
                    {
                        if (left.SelectedItem is TraceChoice source && right.Items.OfType<TraceChoice>()
                            .Where(other => RecordingComparison.SameSource(source.Series.Trace, other.Series.Trace)).ToArray() is [var matched])
                        {
                            right.SelectedItem = matched;
                        }

                        ChangePair(item, left, right);
                    };

                    right.SelectionChanged += (_, _) => ChangePair(item, left, right);

                    if (item.Choice.Baseline.Length > 0)
                    {
                        pair.Children.Add(Labeled("Baseline source", left));
                    }

                    if (item.Choice.Comparison.Length > 0)
                    {
                        pair.Children.Add(Labeled("Comparison source", right));
                    }

                    options.Children.Add(new Expander { Header = $"Pair {item.Choice.Name}", Content = pair,
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
                }
            }

            _metrics.Children.Add(new Expander { Header = category.Key, Content = options,
                IsExpanded = category.Any(item => item.Selected), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
    }

    private void ChangePair(MetricSelection item, ComboBox left, ComboBox right)
    {
        item.Baseline = (left.SelectedItem as TraceChoice)?.Series;
        item.Comparison = (right.SelectedItem as TraceChoice)?.Series;

        RebuildCharts();
        QueueAnalysis();
    }

    private static ComboBox TraceChoices(PerformanceSeries[] readings, PerformanceSeries? selected)
    {
        var options = readings.Select(series => new TraceChoice(series)).ToArray();
        return new ComboBox
        {
            ItemsSource = options,
            SelectedItem = options.FirstOrDefault(item => ReferenceEquals(item.Series, selected)),
            PlaceholderText = "Choose a source",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }

    private static TabItem Tab(string title, Control content) => new()
    {
        Header = title,
        Content = content,
        Theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabTheme")!
    };

    private enum ComparisonPage { Charts, Summary, Thresholds, Pins, FpsDips, FramePacing }

    private static WrapPanel Wrap(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 6, LineSpacing = 5 };
        foreach (var control in controls)
        {
            panel.Children.Add(control);
        }

        return panel;
    }

    private static Control Labeled(string label, Control field)
    {
        AutomationProperties.SetName(field, label);
        return new StackPanel { Spacing = 4, Children = { Caption(label), field } };
    }

    private static NumericUpDown Number() => new()
    {
        Minimum = -1_000_000_000_000,
        Maximum = 1_000_000_000_000,
        Increment = 0.1m,
        FormatString = "0.###",
        ShowButtonSpinner = false,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static string FormatTime(double seconds)
    {
        var wholeSeconds = (long)Math.Abs(seconds);
        return (seconds < 0 ? "−" : "") + string.Create(CultureInfo.CurrentCulture, $"{wholeSeconds / 3600:00}:{wholeSeconds / 60 % 60:00}:{wholeSeconds % 60:00}");
    }

    private bool _updatingGpus;

    private sealed record GpuChoice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed class RunSlot(string name)
    {
        public ComboBox Gpu { get; } = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        public string? SelectedGpu => (Gpu.SelectedItem as GpuChoice)?.Id;
        public IEnumerable<string> GpuIds => Gpu.Items.OfType<GpuChoice>().Select(item => item.Id).OfType<string>();

        public void PopulateGpus(string? selected = null)
        {
            var cards = Recording!.Series
                .Select(item => item.Trace)
                .Where(trace => trace.GpuId is not null)
                .DistinctBy(trace => trace.GpuId)
                .Select((trace, index) => new GpuChoice(trace.GpuId, trace.GpuName ?? $"GPU {index + 1} · {trace.Source}"))
                .ToArray();

            Gpu.IsVisible = cards.Length > 1;
            Gpu.ItemsSource = new[] { new GpuChoice(null, "All sources") }.Concat(cards).ToArray();
            Gpu.SelectedIndex = 0;

            if (selected is not null)
            {
                Match(selected);
            }
        }

        public void Match(string id)
        {
            if (Gpu.IsVisible && Gpu.Items.OfType<GpuChoice>().FirstOrDefault(item => item.Id == id) is { } choice)
            {
                Gpu.SelectedItem = choice;
            }
        }

        public string DefaultName { get; } = name;
        public TextBox Label { get; } = new() { Text = name, MaxLength = 40 };

        public TextBlock Info { get; } = new()
        {
            Text = "No recording loaded",
            Classes = { "caption" },
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        public ContentControl Alert { get; } = DesktopControls.Alert();
        public string Name => string.IsNullOrWhiteSpace(Label.Text) ? DefaultName : Label.Text.Trim();
        public string? FileName { get; set; }
        public PerformanceChartFrame? Recording { get; set; }
        public double Anchor { get; set; }
        public bool Loading { get; set; }

        public void ShowInfo()
        {
            Info.Text = Loading ? "Loading recording…" : Recording is { } recording
                ? $"{FileName}  ·  {recording.StartedAt?.ToLocalTime():g}  ·  {FormatTime(recording.DurationSeconds)}"
                : "No recording loaded";

            ToolTip.SetTip(Info, Info.Text);
        }
    }

    private sealed record NamedRange(string Name, ComparisonInterval Range)
    {
        public override string ToString() => Name;
    }

    private sealed record TraceChoice(PerformanceSeries Series)
    {
        public override string ToString()
        {
            var trace = Series.Trace;

            return trace.Identity.ConnectorId is { } connector
                ? $"{trace.Source} · Connector {connector} · {trace.DeviceId}"
                : $"{trace.Source} · {trace.DeviceId}";
        }
    }

    private sealed class MetricSelection
    {
        public MetricSelection(RecordingComparison.MetricChoice choice)
        {
            Choice = choice;
            (Baseline, Comparison) = choice.DefaultPair();
        }

        public RecordingComparison.MetricChoice Choice { get; }
        public PerformanceSeries? Baseline { get; set; }
        public PerformanceSeries? Comparison { get; set; }
        public bool Selected { get; set; }
        public bool Difference { get; set; }
        public bool Paired => Baseline is not null && Comparison is not null;
    }
}
