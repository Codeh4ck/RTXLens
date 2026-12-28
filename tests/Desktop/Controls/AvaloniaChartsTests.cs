using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RTXLens.App.Controls.Charts;
using RTXLens.App.Views.Performance;
using RTXLens.App.Views.Preview;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Sensors;
using RTXLens.Presentation.Performance;
using RTXLens.Tests.Infrastructure;
using RTXLens.UI.Tests.Performance;

namespace RTXLens.UI.Tests.Controls;

internal static class AvaloniaChartsTests
{
    public static void Run(TestRunner runner, string? screenshotDirectory)
    {
        runner.Run(CurveEditsRespectOptions);
        runner.Run(InvalidImportsKeepTheOpenRecording);
        runner.Run(() => RestoresSingleGpuPickerAfterSimulation(screenshotDirectory));
        runner.Run(ShowsTheSelectedFrameRatePanelWhenNoFpsWasMeasured);
        runner.Run(() => CompareRecordingsInAnOwnedWindow(screenshotDirectory));
        runner.Run(DismissIconFollowsAlertTone);
        runner.Run(ViewportFollowsLatestAndClampsNavigation);
        runner.Run(SeriesGeometryPreservesGapsAndPeaks);
        runner.Run(PerformanceHoverReadsSamplesOmittedFromThePlot);
        runner.Run(() => PreviewRespondsToPointer(screenshotDirectory));
    }

    private static void RestoresSingleGpuPickerAfterSimulation(string? screenshotDirectory)
    {
        const string plugin = "asus-astral";
        var recorder = new PerformanceRecorder();
        recorder.SetConfiguration(new ServiceConfiguration { Plugins = new Dictionary<string, PluginSettings> { [plugin] = new() } });
        var now = DateTimeOffset.UtcNow;
        var pin = new SensorReading(new(plugin, "gpu0", SensorComponent.GpuPin, SensorMetric.Current, 1), SensorUnit.Amperes, 2, now);
        var live = new SensorSnapshot(1, 1, now, [pin], [new PluginHealth(plugin, PluginState.Ready, now, null)], []);
        recorder.Accept(live);
        recorder.SwitchMode("simulation");
        var simulated = live with { Sensors = [pin, pin with { Identity = pin.Identity with { DeviceId = "debug-gpu" } }] };
        recorder.Accept(simulated);
        recorder.SelectMany(simulated.Sensors.Select(reading => reading.Identity.Key), true);
        recorder.Start();
        var observed = DateTimeOffset.UtcNow;
        recorder.Accept(simulated with { Sensors = [.. simulated.Sensors.Select(reading => reading with { ObservedAt = observed })] });

        var window = new Window { Width = 1080, Height = 720, Content = new PerformancePage(recorder) };
        window.Show();
        try
        {
            AvaloniaControlsTests.PumpUntil(() => Sources().Length == 2);
            recorder.SwitchMode("live");
            recorder.Accept(live);
            // Reattach the same page to refresh its existing selectors without waiting for the dispatcher timer.
            var page = window.Content;
            window.Content = null;
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(Sources().SequenceEqual(["ROG Astral"]), "Only the live Astral should remain in the source list.");
            TestAssert.True(window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "ROG Astral · P1"),
                "The live pin selector should omit the device ID.");
            TestAssert.True(recorder.CompletedSession().Series.All(series => series.Trace.Source.Contains(series.Trace.DeviceId)),
                "Both recorded pins should retain distinct identifiers.");
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "performance-live-after-simulation.png");
        }
        finally
        {
            window.Close();
        }

        return;

        string[] Sources() => [.. window.GetVisualDescendants().OfType<CheckBox>().Select(input => input.Content)
            .OfType<string>().Where(label => label.StartsWith("ROG Astral", StringComparison.Ordinal))];
    }

    private static void ShowsTheSelectedFrameRatePanelWhenNoFpsWasMeasured()
    {
        var recorder = new PerformanceRecorder();
        recorder.AcceptForegroundFrameRate(null, available: true);
        var series = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Single(item => item.Trace.PlotGroup == PerformanceTrace.FrameRateCategory);
        recorder.Select(series.Trace.Key, true);

        var window = new Window { Content = new PerformancePage(recorder) };
        window.Show();
        try
        {
            TestAssert.False(FrameRateSections().Any(), "Selecting FPS should not create a plot before recording begins.");
            recorder.Start();
            recorder.AcceptForegroundFrameRate(null, available: true);
            recorder.Stop();
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            var empty = FrameRateSection();
            TestAssert.True(empty.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label is { IsEffectivelyVisible: true, Text: "No frame rate readings were captured." }),
                "A selected FPS trace should explain a completed recording without measured FPS.");
            TestAssert.False(empty.GetVisualDescendants().OfType<XyLineChart>().Single().IsVisible,
                "The empty panel should not draw a placeholder FPS axis.");

            recorder.Start();
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(FrameRateSection().GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label is { IsEffectivelyVisible: true, Text: "Waiting for a frame rate reading." }),
                "A live recording should indicate that it is waiting for frames.");

            recorder.AcceptForegroundFrameRate(120, available: true);
            recorder.AcceptForegroundFrameRate(240, available: true, isDisplayRefreshRate: true);
            recorder.Stop();
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            var plotted = FrameRateSection().GetVisualDescendants().OfType<XyLineChart>().Single();
            TestAssert.True(plotted.IsEffectivelyVisible, "A measured reading should display the chart.");
            TestAssert.Equal("FPS / Hz", plotted.YAxis.Title);
            var measured = plotted.Series.Single(line => line.Label == "FPS");
            var desktop = plotted.Series.Single(line => line.Label == "Desktop framerate");
            TestAssert.Equal<double?>(120, measured.Samples.Span[0].Y);
            TestAssert.Equal<double?>(240, desktop.Samples.Span[0].Y);
            TestAssert.Equal("240 Hz", desktop.FormatValue!(240));
            TestAssert.True(desktop.LineStyle is not null && !Equals(measured.Brush, desktop.Brush),
                "Desktop framerate should use its own dashed line and color.");

            recorder.Clear();
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            TestAssert.False(FrameRateSections().Any(), "Clearing the recording should hide the FPS plot again.");

            var frameTimeTrace = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
                .Single(item => item.Trace.IsFrameTime).Trace;
            recorder.Select(frameTimeTrace.Key, true);
            recorder.Start();
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            var waiting = FrameTimeSection();
            TestAssert.True(waiting.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label is { IsEffectivelyVisible: true, Text: "Waiting for displayed frames from the active app." }),
                "The recorder should show its frame-time waiting state.");
            TestAssert.False(waiting.GetVisualDescendants().OfType<FrameBudgetPicker>().Any(),
                "The budget selector belongs in Compare recordings.");
            recorder.Stop();

            recorder.Import(PerformanceComparisonTests.PacingFixture(comparison: true));
            window.Content = new PerformancePage(recorder);
            Dispatcher.UIThread.RunJobs();
            var frameTime = FrameTimeSection();
            var frameTimePlot = frameTime.GetVisualDescendants().OfType<XyLineChart>().Single();
            TestAssert.True(frameTimePlot.IsEffectivelyVisible && frameTimePlot.Series[0].Samples.Span.ToArray()
                .Contains(new XySample(4, 64)), "The frame-time plot should show the original spike.");
            TestAssert.False(frameTime.GetVisualDescendants().OfType<FrameBudgetPicker>().Any(),
                "The completed recording plot should show measured frame times without budget controls.");
        }
        finally
        {
            window.Close();
        }

        return;

        RTXLens.App.Controls.SectionPanel FrameTimeSection() => window.GetVisualDescendants()
            .OfType<RTXLens.App.Controls.SectionPanel>().Single(section => Equals(section.Header, "Frame time"));

        RTXLens.App.Controls.SectionPanel FrameRateSection() => FrameRateSections().Single();

        IEnumerable<RTXLens.App.Controls.SectionPanel> FrameRateSections() => window.GetVisualDescendants()
            .OfType<RTXLens.App.Controls.SectionPanel>().Where(panel => Equals(panel.Header, "Frame rate"));
    }

    private static void CompareRecordingsInAnOwnedWindow(string? screenshotDirectory)
    {
        var recorder = new PerformanceRecorder();
        recorder.Import(PerformanceComparisonTests.Fixture());
        var original = recorder.CompletedSession();
        var page = new PerformancePage(recorder);
        var owner = new Window { Content = page };
        var application = Application.Current!;
        var previousTheme = application.RequestedThemeVariant;
        application.RequestedThemeVariant = ThemeVariant.Dark;
        owner.Show();
        try
        {
            var compare = page.GetVisualDescendants().OfType<Button>().Single(button =>
                button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Compare recordings"));
            AvaloniaControlsTests.InvokeButton(compare);
            var comparison = owner.OwnedWindows.OfType<PerformanceComparisonWindow>().Single();
            AvaloniaControlsTests.InvokeButton(compare);
            TestAssert.Equal(1, owner.OwnedWindows.OfType<PerformanceComparisonWindow>().Count());

            Complete(comparison.LoadRecordingAsync(true, "baseline.json", () => Task.FromResult(original)));
            Complete(comparison.LoadRecordingAsync(false, "comparison.html", async () =>
            {
                var report = PerformanceHtmlExporter.Export(PerformanceComparisonTests.Fixture(comparison: true));
                await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(report));
                return await PerformanceRecordingFile.ReadAsync(stream);
            }));
            try
            {
                AvaloniaControlsTests.PumpUntil(() => Plots().Any(chart => chart.Series.Count == 2));
            }
            catch (InvalidOperationException failure)
            {
                AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-failed.png");
                var text = string.Join(" | ", comparison.GetVisualDescendants().OfType<TextBlock>()
                    .Where(label => label.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(label.Text)).Select(label => label.Text));
                throw new InvalidOperationException($"Expected paired comparison charts. {text}", failure);
            }
            TestAssert.True(Plots().Where(chart => chart.Series.Count == 2).All(chart => chart.Series[1].LineStyle is not null),
                "Overlay styles need to distinguish the two runs.");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison.png");

            var alignment = comparison.GetVisualDescendants().OfType<Expander>().Single(item =>
                Avalonia.Automation.AutomationProperties.GetName(item) == "Alignment and range");
            alignment.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var baselineAnchor = FindNumber("Baseline (s)");
            var comparisonAnchor = FindNumber("Comparison (s)");
            var chart = Plots().First(item => item is { IsEffectivelyVisible: true, Series.Count: 2 });
            var position = chart.TranslatePoint(chart.GetPlotLayout().Plot.Center, comparison)!.Value;
            alignment.Focus();
            comparison.MouseMove(position, RawInputModifiers.None);
            comparison.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
            AvaloniaControlsTests.PumpUntil(() => baselineAnchor.Value > 0);
            comparison.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            AvaloniaControlsTests.PumpUntil(() => comparisonAnchor.Value > 0);
            comparison.MouseMove(new Point(18, 12), RawInputModifiers.None);
            var savedAnchor = baselineAnchor.Value;
            comparison.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(savedAnchor, baselineAnchor.Value);

            AvaloniaControlsTests.InvokeButton(FindButton("Reset alignment"));
            var help = FindButton("Comparison and alignment help");
            TestAssert.True(help.GetVisualAncestors().Contains(alignment), "The help button belongs inside the expander header.");
            var helpPoint = help.TranslatePoint(new Point(help.Bounds.Width / 2, help.Bounds.Height / 2), comparison)!.Value;
            comparison.MouseDown(helpPoint, MouseButton.Left, RawInputModifiers.None);
            comparison.MouseUp(helpPoint, MouseButton.Left, RawInputModifiers.None);
            AvaloniaControlsTests.PumpUntil(() => comparison.OwnedWindows.Count > 0);
            TestAssert.True(alignment.IsExpanded, "Opening help must not collapse the alignment controls.");
            var guide = comparison.OwnedWindows.Single();
            TestAssert.True(guide.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text?.Contains("Ctrl+1", StringComparison.Ordinal) == true), "The help popup should document the hover shortcuts.");
            TestAssert.True(guide.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Green dotted lines"),
                "Alignment help should identify the selected range markers.");
            AvaloniaControlsTests.Capture(guide, screenshotDirectory, "performance-comparison-guide.png");
            guide.Close();
            MatchFieldHeight("Baseline (s)", "Align", "Reset alignment");
            MatchFieldHeight("Range start (s)", "Apply range", "Use visible range", "Use overlap");
            MatchFieldEdges("Baseline (s)", "Align", "Align");
            MatchFieldEdges("Comparison (s)", "Reset alignment", "Reset alignment");
            MatchFieldEdges("Range start (s)", "Apply range", "Apply range");
            MatchFieldEdges("Range end (s)", "Use visible range", "Use overlap");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-alignment.png");
            alignment.IsExpanded = false;

            var toggle = comparison.GetVisualDescendants().OfType<CheckBox>().First(item => Equals(item.Content, "Show difference"));
            toggle.IsChecked = true;
            AvaloniaControlsTests.PumpUntil(() => Plots().Any(chart => chart.Series.Count == 1 && chart.YAxis.Title == "Difference"));

            Complete(comparison.LoadRecordingAsync(false, "broken.json", () =>
                Task.FromException<PerformanceChartFrame>(new InvalidDataException("Invalid comparison recording."))));
            AvaloniaControlsTests.PumpUntil(() => HasText("comparison.html") && comparison.GetVisualDescendants()
                .OfType<ContentControl>().Any(control => control is { IsVisible: true, Content: "Invalid comparison recording." }));
            Complete(comparison.LoadRecordingAsync(false, "comparison.html", () =>
                Task.FromResult(PerformanceComparisonTests.Fixture(comparison: true))));

            var heading = comparison.GetVisualDescendants().OfType<TabControl>().Single();
            heading.SelectedIndex = 1;
            AvaloniaControlsTests.PumpUntil(() => HasText("−70 W"));
            CheckEventTable("Difference");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-summary.png");
            alignment.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var rangeStart = FindNumber("Range start (s)");
            var rangeEnd = FindNumber("Range end (s)");
            rangeStart.Value = 1;
            rangeEnd.Value = 8;
            AvaloniaControlsTests.InvokeButton(FindButton("Apply range"));
            comparison.GetVisualDescendants().OfType<TextBox>().Single(text => text.PlaceholderText == "Range name").Text = "Benchmark";
            AvaloniaControlsTests.InvokeButton(FindButton("Save range"));
            AvaloniaControlsTests.InvokeButton(FindButton("Use overlap"));
            var ranges = comparison.GetVisualDescendants().OfType<ComboBox>().Single(list =>
                Avalonia.Automation.AutomationProperties.GetName(list) == "Named ranges");
            ranges.SelectedIndex = -1;
            ranges.SelectedIndex = 0;
            TestAssert.Equal<decimal?>(1, rangeStart.Value);
            TestAssert.Equal<decimal?>(8, rangeEnd.Value);
            alignment.IsExpanded = false;

            heading.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            FindNumber("Threshold").Value = 400;
            AvaloniaControlsTests.InvokeButton(FindButton("Compare threshold"));
            AvaloniaControlsTests.PumpUntil(() => HasText("Time above 400 W"));
            var metric = comparison.GetVisualDescendants().OfType<ComboBox>().Single(control =>
                Avalonia.Automation.AutomationProperties.GetName(control) == "Metric");
            var threshold = FindNumber("Threshold");
            var compareThreshold = FindButton("Compare threshold");
            TestAssert.True(metric.Bounds.Width <= 240, "The metric picker should fit in the compact threshold form.");
            TestAssert.True(Right(metric) < Left(threshold) && Right(threshold) < Left(compareThreshold),
                "The threshold controls should fit on one row at the default window width.");
            var thresholdBottom = threshold.TranslatePoint(new Point(0, threshold.Bounds.Height), comparison)!.Value.Y;
            var buttonBottom = compareThreshold.TranslatePoint(new Point(0, compareThreshold.Bounds.Height), comparison)!.Value.Y;
            TestAssert.True(Math.Abs(thresholdBottom - buttonBottom) < 1, "The compare button should line up with the threshold field.");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-threshold.png");

            heading.SelectedIndex = 3;
            AvaloniaControlsTests.PumpUntil(() => HasText("Peak pin spread"));
            var bars = comparison.GetVisualDescendants().OfType<RTXLens.App.Controls.PinTrack>().ToArray();
            TestAssert.Equal(12, bars.Length);
            TestAssert.True(bars.All(bar => bar.PeakFraction > bar.FillFraction), "A peak marker should show above each average-current bar.");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-pins.png");

            heading.SelectedIndex = 4;
            AvaloniaControlsTests.PumpUntil(() => HasText("No measured FPS drops"));
            alignment.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.InvokeButton(FindButton("Use overlap"));
            AvaloniaControlsTests.PumpUntil(() => HasText("142 → 124 FPS"));
            CheckEventTable("Reading");
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-fps-dips.png");
            AvaloniaControlsTests.InvokeButton(FindButton("Jump to chart"));
            AvaloniaControlsTests.PumpUntil(() => heading.SelectedIndex == 0);

            AvaloniaControlsTests.InvokeButton(FindButton("Swap runs"));
            heading.SelectedIndex = 1;
            AvaloniaControlsTests.PumpUntil(() => HasText("+70 W"));
            TestAssert.Equal(original.SessionId, recorder.CompletedSession().SessionId);
            TestAssert.Equal(original.SampleCount, recorder.CompletedSession().SampleCount);

            heading.SelectedIndex = 5;
            AvaloniaControlsTests.PumpUntil(() => HasText("No displayed frames in this range."));
            Complete(comparison.LoadRecordingAsync(true, "baseline-pacing.json", () =>
                Task.FromResult(PerformanceComparisonTests.PacingFixture(comparison: false))));
            Complete(comparison.LoadRecordingAsync(false, "comparison-pacing.json", () =>
                Task.FromResult(PerformanceComparisonTests.PacingFixture(comparison: true))));
            heading.SelectedIndex = 5;
            AvaloniaControlsTests.PumpUntil(() => HasText("64 ms") && HasText("99th-percentile frame time"));
            var frameBudget = comparison.GetVisualDescendants().OfType<FrameBudgetPicker>().Single();
            frameBudget.SelectedIndex = 3;
            AvaloniaControlsTests.PumpUntil(() => HasText("Frames over 8"));
            CheckEventTable("Over budget");
            alignment.IsExpanded = false;
            comparison.MouseMove(new Point(18, 12), RawInputModifiers.None);
            AvaloniaControlsTests.Capture(comparison, screenshotDirectory, "performance-comparison-frame-pacing.png");
            var slowFrames = comparison.GetVisualDescendants().OfType<ListBox>().Single(list =>
                list.IsEffectivelyVisible && list.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "00:00:04.000"));
            slowFrames.SelectedIndex = 0;
            AvaloniaControlsTests.InvokeButton(FindButton("Jump to chart"));
            AvaloniaControlsTests.PumpUntil(() => heading.SelectedIndex == 0
                && Plots().Any(plot => plot.Guides.Any(guide => guide.Axis == XyAxisDirection.Y && Math.Abs(guide.Value - (1000d / 120)) < 0.001)
                    && plot.Series.Any(series => series.Samples.Span.ToArray().Contains(new XySample(4, 64)))));
            comparison.Close();

            bool HasText(string fragment) => comparison.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text?.Contains(fragment, StringComparison.Ordinal) == true);
            IEnumerable<XyLineChart> Plots() => comparison.GetVisualDescendants().OfType<XyLineChart>();
            void MatchFieldHeight(string field, params string[] buttons)
            {
                var height = FindNumber(field).Bounds.Height;
                foreach (var button in buttons)
                {
                    TestAssert.True(Math.Abs(FindButton(button).Bounds.Height - height) < 1,
                        $"The {button} button should match the height of the {field} field.");
                }
            }

            double Left(Control control) => control.TranslatePoint(default, comparison)!.Value.X;
            double Right(Control control) => Left(control) + control.Bounds.Width;

            void MatchFieldEdges(string field, string leftButton, string rightButton)
            {
                var input = FindNumber(field);
                TestAssert.True(Math.Abs(Left(input) - Left(FindButton(leftButton))) < 1,
                    $"The {leftButton} button should start at the {field} field's left edge.");
                TestAssert.True(Math.Abs(Right(input) - Right(FindButton(rightButton))) < 1,
                    $"The {rightButton} button should end at the {field} field's right edge.");
            }

            void CheckEventTable(string heading)
            {
                TestAssert.True(comparison.GetVisualDescendants().OfType<Border>().Any(border =>
                    border.IsEffectivelyVisible && border.Classes.Contains("event-header") &&
                    border.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == heading)),
                    $"The {heading} column should use the Event Log header style.");
                TestAssert.True(comparison.GetVisualDescendants().OfType<ListBox>().Any(list =>
                    list.IsEffectivelyVisible && list.Classes.Contains("event-rows") &&
                    list.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.IsEffectivelyVisible)),
                    $"The {heading} table should display rows in the Event Log style.");
            }

            NumericUpDown FindNumber(string name) => comparison.GetVisualDescendants().OfType<NumericUpDown>().Single(control =>
                Avalonia.Automation.AutomationProperties.GetName(control) == name);
            Button FindButton(string caption) => comparison.GetVisualDescendants().OfType<Button>()
                .Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == caption);
        }
        finally
        {
            owner.Close();
            application.RequestedThemeVariant = previousTheme;
        }

        return;

        static void Complete(Task task)
        {
            AvaloniaControlsTests.PumpUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
    }

    private static void InvalidImportsKeepTheOpenRecording()
    {
        var recorder = new PerformanceRecorder();
        recorder.Import(PerformanceRecordingTests.Fixture());
        var original = recorder.CompletedSession();
        var page = new PerformancePage(recorder);
        var window = new Window { Content = page };
        window.Show();
        try
        {
            Check(new MemoryStream([.. "<html></html>"u8]), "The HTML file does not contain an RTX Lens recording.");
            Check(new MemoryStream([.. "{"u8]), "The recording file contains invalid data.");
            Check(new MemoryStream([.. """{"schemaVersion":99}"""u8]), "This recording file version is unsupported.");
            Check(new OversizedStream(), "The recording exceeds the supported file size.");
            var warning = FindWarning();
            AvaloniaControlsTests.InvokeButton(warning.GetVisualDescendants().OfType<Button>().Single());
            TestAssert.False(warning.IsVisible, "Dismissing the import warning must hide it.");

            var recording = System.Text.Encoding.UTF8.GetBytes(PerformanceRecordingFile.Serialize(original));
            var import = page.ImportAsync(() => Task.FromResult<Stream?>(new MemoryStream(recording)));
            AvaloniaControlsTests.PumpUntil(() => import.IsCompleted);
            import.GetAwaiter().GetResult();
            TestAssert.True(warning.IsVisible && warning.Classes.Contains("success"), "A valid import must replace the warning with success.");
            TestAssert.Equal($"Imported recording · {original.SampleCount:N0} samples", warning.Content as string);
            AvaloniaControlsTests.InvokeButton(warning.GetVisualDescendants().OfType<Button>().Single());
            TestAssert.False(warning.IsVisible, "The import success banner should dismiss.");
        }
        finally
        {
            window.Close();
        }

        return;

        ContentControl FindWarning() => page.GetVisualDescendants().OfType<ContentControl>()
            .Single(control => control.Classes.Contains("banner") && control.Classes.Contains("warning"));

        void Check(Stream stream, string message)
        {
            var task = page.ImportAsync(() => Task.FromResult<Stream?>(stream));
            TestAssert.True(SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return task.IsCompleted;
            }, TimeSpan.FromSeconds(5)), "The import dialog must finish.");
            task.GetAwaiter().GetResult();
            var warning = FindWarning();
            TestAssert.True(warning.IsVisible, "Show the import warning banner.");
            TestAssert.Equal(message, warning.Content as string);
            TestAssert.Equal(original.SessionId, recorder.CompletedSession().SessionId);
            TestAssert.Equal(original.SampleCount, recorder.CompletedSession().SampleCount);
        }
    }

    private static void DismissIconFollowsAlertTone()
    {
        var alert = App.Views.Shell.DesktopControls.Alert("Test alert", "warning", () => { });
        var window = new Window { Content = alert };
        window.Show();
        try
        {
            foreach (var tone in new[] { "warning", "error", "success" })
            {
                App.Views.Shell.DesktopControls.SetAlert(alert, "Test alert", tone);
                Dispatcher.UIThread.RunJobs();
                var close = alert.GetVisualDescendants().OfType<Button>().Single();
                var glyph = (PathIcon)close.Content!;
                TestAssert.Equal(((ISolidColorBrush)alert.Foreground!).Color, ((ISolidColorBrush)glyph.Foreground!).Color);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class OversizedStream : MemoryStream
    {
        public override long Length => PerformanceRecordingFile.MaximumFileBytes + 1L;
    }

    private static void CurveEditsRespectOptions()
    {
        var editor = new SimpleCurveControl
        {
            XAxis = new XyAxis(new XyRange(0, 100)),
            YAxis = new XyAxis(new XyRange(0, 100)),
            Points = [new Point(20, 50), new Point(30, 30), new Point(40, 90)],
            EditingOptions = new XyCurveEditingOptions(XStep: 1, YStep: 5, MinimumXSpacing: 10, MaximumPointCount: 4)
        };

        TestAssert.True(editor.TryMovePoint(1, new Point(36, 33)), "The point should move vertically within the neighbor limits.");
        TestAssert.Equal(new Point(30, 35), editor.Points[1]);
        TestAssert.False(editor.TryInsertPoint(new Point(35, 10)), "Insertion cannot violate the minimum spacing.");
        TestAssert.True(editor.TryInsertPoint(new Point(60.1, 22.8)), "A point can be added after the last point.");
        TestAssert.Equal(new Point(60, 25), editor.Points[^1]);
        TestAssert.False(editor.TryInsertPoint(new Point(80, 25)), "Insertion must respect the configured point limit.");

        editor.EditingOptions = editor.EditingOptions with { CanMoveX = false, CanInsertPoints = false, CanRemovePoints = false };
        TestAssert.True(editor.TryMovePoint(1, new Point(15, 43)), "A point on a fixed X grid may still move along Y.");
        TestAssert.Equal(new Point(30, 45), editor.Points[1]);
        TestAssert.False(editor.TryRemovePoint(1), "Removing points from a fixed grid is disabled.");
        TestAssert.False(editor.TryInsertPoint(new Point(80, 25)), "Adding points to a fixed grid is disabled.");

        editor.IsReadOnly = true;
        TestAssert.False(editor.TryMovePoint(1, new Point(30, 55)), "Read-only curves must reject edits.");
    }

    private static void ViewportFollowsLatestAndClampsNavigation()
    {
        var chart = new XyLineChart { XAxis = new XyAxis(new XyRange(0, 100)) };

        chart.Zoom(2, anchor: 50);
        TestAssert.Equal(new XyRange(25, 75), chart.VisibleXRange);

        chart.FollowLatest = true;
        TestAssert.Equal(new XyRange(50, 100), chart.VisibleXRange);
        chart.XAxis = chart.XAxis with { Range = new XyRange(0, 120) };
        TestAssert.Equal(new XyRange(70, 120), chart.VisibleXRange);

        chart.Pan(-0.5);
        TestAssert.Equal(new XyRange(45, 95), chart.VisibleXRange);
        TestAssert.False(chart.FollowLatest, "Manual navigation must pause live following.");

        chart.GoToStart();
        TestAssert.Equal(new XyRange(0, 50), chart.VisibleXRange);
        chart.GoToEnd();
        TestAssert.Equal(new XyRange(70, 120), chart.VisibleXRange);

        chart.XAxis = chart.XAxis with { Range = new XyRange(0, 40) };
        TestAssert.Equal(new XyRange(0, 40), chart.GetPlotLayout().X);
        chart.Fit();
        TestAssert.Equal<XyRange?>(null, chart.VisibleXRange);
    }

    private static void SeriesGeometryPreservesGapsAndPeaks()
    {
        var x = new XyAxis(new XyRange(0, 10));
        var y = new XyAxis(new XyRange(0, 10));
        var layout = new XyPlotLayout(new Size(600, 250), x, y, x.Range, Brushes.White);
        XySample[] samples =
        [
            new(0, 1), new(1, 1), new(1.001, 8), new(1.002, 2), new(2, 1),
            new(4, null), new(6, 9), new(8, 9), new(10, 9)
        ];

        var path = XySeriesPath.Build(samples, layout, 1);
        var pen = new Pen(Brushes.White, 1.6);
        TestAssert.True(path.StrokeContains(pen, layout.ToScreen(new Point(1.001, 7.8))), "A peak within one pixel must remain visible.");
        TestAssert.False(path.StrokeContains(pen, layout.ToScreen(new Point(4, 5))), "Missing samples must break the line.");
        TestAssert.Equal<XySample?>(new XySample(4, null), XySeriesPath.FindSample(samples, 4, x.Range, atOrBefore: false));
        TestAssert.Equal<XySample?>(new XySample(6, 9), XySeriesPath.FindSample(samples, 6.1, x.Range, atOrBefore: true));
    }

    private static void PerformanceHoverReadsSamplesOmittedFromThePlot()
    {
        var fixture = PerformanceRecordingTests.Fixture();
        var samples = Enumerable.Range(0, 20_000)
            .Select(index => new PerformanceSample(index / 500d, index % 17)).ToArray();
        samples[10_000] = new PerformanceSample(20, null);

        var series = fixture.Series[0] with { Selected = true, Count = samples.Length, Samples = samples };
        var recorder = new PerformanceRecorder(TimeProvider.System);
        recorder.Import(fixture with { Series = [series], DurationSeconds = 40, SampleCount = samples.Length - 1 });

        var window = new Window { Width = 1024, Height = 720, Content = new PerformancePage(recorder) };
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var chart = window.GetVisualDescendants().OfType<XyLineChart>().Single();
            var visible = chart.GetPlotLayout().X;
            var plotted = chart.Series.Single().Samples.ToArray().Select(sample => sample.X).ToHashSet();
            var omitted = samples.First(sample => sample.Seconds is > 1 and < 19 && !plotted.Contains(sample.Seconds));

            TestAssert.Equal<XySample?>(new XySample(omitted.Seconds, omitted.Value),
                chart.ReadHoverSamples(omitted.Seconds, visible)[0]);
            TestAssert.Equal<XySample?>(null, chart.ReadHoverSamples(19.999, visible)[0]);
            TestAssert.Equal("00:00:01.234", chart.XAxis.FormatReadout(1.234));

            chart.VisibleXRange = new XyRange(8.236, 17.236);
            AssertWholeSecondTicks(chart, [10, 12, 14, 16]);

            chart.Zoom(3, anchor: 11.836);
            AssertWholeSecondTicks(chart, [11, 12, 13]);

            chart.Zoom(0.5, anchor: 11.836);
            AssertWholeSecondTicks(chart, [10, 12, 14]);

            chart.VisibleXRange = new XyRange(11.7, 11.9);
            AssertWholeSecondTicks(chart, []);

            recorder.Clear();
            TestAssert.Equal<XySample?>(null, chart.ReadHoverSamples(omitted.Seconds, visible)[0]);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertWholeSecondTicks(XyLineChart chart, double[] expected)
    {
        var layout = chart.GetPlotLayout();
        TestAssert.True(expected.SequenceEqual(layout.HorizontalTicks.Select(tick => tick.Value)),
            "Axis ticks should land only on the expected whole seconds.");

        foreach (var tick in layout.HorizontalTicks)
        {
            var position = new Point(layout.ToScreenX(tick.Value), layout.Plot.Center.Y);
            var cursorTime = layout.ToData(position).X;

            TestAssert.Equal(chart.XAxis.Format(tick.Value) + ".000", chart.XAxis.FormatReadout(cursorTime));
        }
    }

    private static void PreviewRespondsToPointer(string? screenshotDirectory)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var preview = new ChartsPreviewWindow { Height = 910 };
        preview.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();

            var curve = preview.FindControl<SimpleCurveControl>("FanCurve")!;
            var chart = preview.FindControl<XyLineChart>("PerformancePlot")!;
            var origin = ChartPoint(preview, curve, new Point(60, 50));
            var destination = ChartPoint(preview, curve, new Point(64, 62));
            AvaloniaControlsTests.Capture(preview, screenshotDirectory, "charts-preview.png");

            preview.MouseMove(origin, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(preview, screenshotDirectory, "charts-curve-hover.png");

            preview.MouseDown(origin, MouseButton.Left, RawInputModifiers.None);
            preview.MouseMove(destination, RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(new Point(60, 50), curve.Points[2]);
            AvaloniaControlsTests.Capture(preview, screenshotDirectory, "charts-drag.png");

            preview.MouseUp(destination, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(new Point(64, 62), curve.Points[2]);

            chart.Zoom(2, anchor: 40);
            Dispatcher.UIThread.RunJobs();
            var from = ChartPoint(preview, chart, new Point(40, 30));
            var to = ChartPoint(preview, chart, new Point(35, 30));
            preview.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            preview.MouseMove(to, RawInputModifiers.LeftMouseButton);
            preview.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(Math.Abs(chart.VisibleXRange!.Minimum - 25) < 0.01, "Dragging the line chart should pan the viewport.");

            chart.Fit();
            chart.ShowLegendValues = true;
            Dispatcher.UIThread.RunJobs();
            preview.MouseMove(ChartPoint(preview, chart, new Point(7, 8)), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(preview, screenshotDirectory, "charts-hover.png");
        }
        finally
        {
            preview.Close();
        }
    }

    private static Point ChartPoint(Window window, XyPlot plot, Point data) =>
        plot.TranslatePoint(plot.GetPlotLayout().ToScreen(data), window)!.Value;
}