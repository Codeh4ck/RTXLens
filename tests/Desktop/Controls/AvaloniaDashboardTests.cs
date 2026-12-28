using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RTXLens.App.Controls;
using RTXLens.App.Controls.Charts;
using RTXLens.App.Platform.Startup;
using RTXLens.App.Themes;
using RTXLens.App.ViewModels.Appearance;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Configuration;
using RTXLens.App.Views.Diagnostics;
using RTXLens.App.Views.Hardware;
using RTXLens.App.Views.Performance;
using RTXLens.App.Views.Safeguard;
using RTXLens.App.Views.Shell;
using RTXLens.Client.Http;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Diagnostics;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Monitoring;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Updates;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts.Safeguard;
using RTXLens.Presentation.Configuration;
using RTXLens.Presentation.Msi.Afterburner;
using RTXLens.Presentation.Performance;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;
using RTXLens.SafeguardReporting;
using RTXLens.Tests.Infrastructure;
using RTXLens.UI.Tests.TestDoubles;

namespace RTXLens.UI.Tests.Controls;

internal static class AvaloniaDashboardTests
{
    public static void OpensWarningHistory(string? screenshots)
    {
        var now = DateTimeOffset.Now;
        const string detail = "P1: 11.4 A / P2: 7.87 A / P3: 7.91 A";
        var readings = Enumerable.Range(1, 6).SelectMany(pin => new SensorReading[]
        {
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPin, SensorMetric.Current, pin),
                SensorUnit.Amperes, pin switch { 1 => 11.399999618530273, 4 => 7.2, 5 => 0.52, 6 => 6.8, _ => 7.889999866485596 }, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPin, SensorMetric.Voltage, pin),
                SensorUnit.Volts, pin switch { 2 => 12.71, 4 => 12.9, _ => 11.91 }, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPin, SensorMetric.Power, pin), SensorUnit.Watts, 93.04, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPin, SensorMetric.OvercurrentDetected, pin), SensorUnit.Boolean, pin == 1 ? 1 : 0, now)
        }).Concat([
            new(new("asus-astral", "test-gpu", SensorComponent.GpuConnector, SensorMetric.Current, 1), SensorUnit.Amperes, 43.48, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuConnector, SensorMetric.Power, 1), SensorUnit.Watts, 517.84, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuConnector, SensorMetric.Voltage, 1), SensorUnit.Volts, 11.91, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuCore, SensorMetric.Utilization), SensorUnit.Percent, 96, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuCore, SensorMetric.Clock), SensorUnit.Megahertz, 2842, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuCore, SensorMetric.Temperature), SensorUnit.Celsius, 56, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuMemory, SensorMetric.Clock), SensorUnit.Megahertz, 15001, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuMemory, SensorMetric.Temperature), SensorUnit.Celsius, 54, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuFan, SensorMetric.FanSpeed, 1), SensorUnit.Rpm, 0, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuFan, SensorMetric.FanDuty, 1), SensorUnit.Percent, 30, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuFan, SensorMetric.FanSpeed, 2), SensorUnit.Rpm, 900, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuConnector, SensorMetric.ImbalanceDetected, 1), SensorUnit.Boolean, 1, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuCore, SensorMetric.Voltage), SensorUnit.Volts, 0.912, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuMemory, SensorMetric.MemoryUsed), SensorUnit.Megabytes, 4096, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuMemory, SensorMetric.MemoryTotal), SensorUnit.Megabytes, 32768, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuMemory, SensorMetric.MemoryFree), SensorUnit.Megabytes, 28672, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit), SensorUnit.Watts, 600, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPowerLimits, SensorMetric.DefaultPowerLimit), SensorUnit.Watts, 600, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPowerLimits, SensorMetric.MinimumPowerLimit), SensorUnit.Watts, 400, now),
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPowerLimits, SensorMetric.MaximumPowerLimit), SensorUnit.Watts, 600, now),
            Pcie(SensorMetric.LinkGeneration, SensorUnit.Count, 5),
            Pcie(SensorMetric.LinkWidth, SensorUnit.Count, 8),
            Pcie(SensorMetric.MaximumSystemLinkGeneration, SensorUnit.Count, 5),
            Pcie(SensorMetric.MaximumGpuLinkGeneration, SensorUnit.Count, 5),
            Pcie(SensorMetric.ReplayCount, SensorUnit.Count, 0),
            Pcie(SensorMetric.ReplayRolloverCount, SensorUnit.Count, 0),
            Pcie(SensorMetric.MaximumLinkWidth, SensorUnit.Count, 16),
            Pcie(SensorMetric.MaximumLinkSpeed, SensorUnit.MegabitsPerSecond, 5),
            Pcie(SensorMetric.ReceiveThroughput, SensorUnit.BytesPerSecond, 52 * 1024 * 1024),
            Pcie(SensorMetric.TransmitThroughput, SensorUnit.BytesPerSecond, 669 * 1024)
        ]).ToArray();

        var incident = new RTXLens.Contracts.Warnings.WarningIncident(Guid.NewGuid(), "warning", "Pin overcurrent", "asus-astral",
            now.AddMinutes(-3), null, "Interrupted")
        {
            Detail = detail, DeviceId = "test-gpu", CapturedAt = now, Readings = readings,
            Thresholds =
            [
                new("Pin overcurrent", SensorUnit.Amperes, 7.5, 11.4, true) { Pin = 1, DurationMs = 3000, Detected = true },
                new("Imbalance", SensorUnit.Percent, 30, 182.6, true) { MinimumCurrent = 6, DurationMs = 3000, Detected = true },
                new("Low pin voltage", SensorUnit.Volts, 11.5, null, false) { IsMinimum = true },
                new("High pin voltage", SensorUnit.Volts, 12.5, null, true)
                {
                    Detected = true, OffendingPins = [new(2, 12.71), new(4, 12.9)]
                }
            ]
        };
        var second = incident with
        {
            Id = Guid.NewGuid(), Source = "generic-nvidia", Title = "Core temperature", Status = "Active",
            Detail = "84.2 °C - threshold 81.0 °C", Thresholds = [], Readings = []
        };
        var clearRequests = 0;
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/history"))
            {
                if (request.Method == HttpMethod.Delete)
                {
                    clearRequests++;
                }

                return System.Text.Json.JsonSerializer.Serialize(clearRequests == 0 ? [incident, second] : [second],
                    ClientJsonContext.Default.WarningIncidentArray);
            }

            return System.Text.Json.JsonSerializer.Serialize(
                request.RequestUri.AbsolutePath.EndsWith(second.Id.ToString(), StringComparison.Ordinal) ? second : incident,
                ClientJsonContext.Default.WarningIncident);
        })) { BaseAddress = address });
        var frame = DashboardFixture(shell) with { Warnings = new("fixture", 1, true,
            [new("pin", "asus-astral", "test-gpu", "overcurrent", incident.Title, incident.Detail,
                Contracts.Warnings.WarningPhase.Active, incident.Id.ToString("N"), now, new(), 1, now)]) };
        shell.Dashboard.Apply(frame, shell.Preferences, now);
        var window = new ShellWindow(shell) { Width = 1180, Height = 700 };
        window.Show();
        try
        {
            window.ShowCurrentWarnings();
            var warningValue = 11.4.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " A";
            AvaloniaControlsTests.PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == warningValue));
            AvaloniaControlsTests.Capture(window, screenshots, "active-warnings.png");
            shell.Dashboard.Apply(frame with { Warnings = frame.Warnings! with { States = [] } }, shell.Preferences, now);
            AvaloniaControlsTests.PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "No active warnings"));
            AvaloniaControlsTests.Capture(window, screenshots, "warnings-clear.png");
            ClickShellAction(window, "Open history");
            AvaloniaControlsTests.PumpUntil(() => window.GetVisualDescendants().OfType<ListBox>().Any(l => l.ItemCount == 2));
            var list = window.GetVisualDescendants().OfType<ListBox>().Single();
            list.SelectedIndex = 0;
            AvaloniaControlsTests.Capture(window, screenshots, "warning-history.png");
            if (screenshots is not null)
            {
                window.SetRenderScaling(1.25);
                AvaloniaControlsTests.Capture(window, screenshots, "warning-history-125.png");
                window.SetRenderScaling(1.5);
                AvaloniaControlsTests.Capture(window, screenshots, "warning-history-150.png");
                window.SetRenderScaling(1);
            }
            var source = window.GetVisualDescendants().OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Filter by source");
            source.SelectedItem = "ROG Astral";
            TestAssert.Equal(1, list.ItemCount);
            list.SelectedIndex = 0;
            AvaloniaControlsTests.PumpUntil(() => list.GetVisualDescendants().OfType<ListBoxItem>().Any(item => item.IsSelected));
            var row = list.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsSelected);
            var position = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            for (var click = 0; click < 2; click++)
            {
                window.MouseDown(position, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(position, MouseButton.Left, RawInputModifiers.None);
            }
            AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
            var info = window.OwnedWindows.Single();
            var formatted = 11.4.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) + " A";
            AvaloniaControlsTests.PumpUntil(() => info.GetVisualDescendants().OfType<ReadingText>().Any(t => t.Reading == formatted));
            TestAssert.True(info.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "GPU pins"), "Pin readings must be grouped by connector.");
            var labels = info.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
            var values = info.GetVisualDescendants().OfType<ReadingText>().Select(text => text.Reading).ToArray();
            TestAssert.True(labels.Contains("Current") && labels.Contains("Pin 1") && labels.Contains("Pin 6")
                && labels.Contains("Fan 1") && labels.Contains("Fan 2"), "Captured cards must show user-facing labels.");
            TestAssert.True(labels.Contains("Overcurrent + Imbalance") && labels.Contains("Imbalance") && labels.Contains("No issue"),
                "Pins must display combined, individual, and clear statuses.");
            TestAssert.True(labels.Contains(WarningVisuals.InterruptedExplanation), "Interrupted incidents must explain the missing end.");
            TestAssert.True(labels.Contains("Warning thresholds") && !labels.Contains("Detected") && !labels.Contains("Not detected")
                && labels.Contains("≤ " + GpuStatusViewModel.Format(11.5, "V", 2)),
                "Thresholds must show the comparisons and use highlights for triggered rules.");
            var sections = info.GetVisualDescendants().OfType<SectionPanel>().ToArray();
            var thresholdsPanel = sections.Single(panel => Equals(panel.Header, "Warning thresholds"));
            TestAssert.False(thresholdsPanel.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Imbalance"),
                "Imbalance belongs above the pins.");
            var pinPanel = sections.Single(panel => Equals(panel.Header, "GPU pins"));
            var imbalanceRow = pinPanel.GetVisualDescendants().OfType<TextBlock>().First(label => label.Text == "Imbalance")
                .GetVisualAncestors().OfType<Border>().First();
            Application.Current!.TryGetResource("ErrorSurfaceBrush", info.ActualThemeVariant, out var dangerSurface);
            TestAssert.Equal(((ISolidColorBrush)dangerSurface!).Color, ((ISolidColorBrush)imbalanceRow.Background!).Color);
            Border PinCard(string name) => pinPanel.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == name)
                .GetVisualAncestors().OfType<Border>().First();
            Color ThemeColor(string key)
            {
                Application.Current!.TryGetResource(key, info.ActualThemeVariant, out var resource);
                return ((ISolidColorBrush)resource!).Color;
            }
            var voltageFault = PinCard("Pin 4");
            TestAssert.Equal(ThemeColor("InsetBrush"), ((ISolidColorBrush)voltageFault.Background!).Color);
            TestAssert.Equal(ThemeColor("ErrorBrush"), ((ISolidColorBrush)voltageFault.BorderBrush!).Color);
            TestAssert.Equal(ThemeColor("SuccessBrush"), ((ISolidColorBrush)voltageFault.GetVisualDescendants().OfType<ReadingText>().Single().Foreground!).Color);
            var highVoltage = voltageFault.GetVisualDescendants().OfType<TextBlock>().Single(text =>
                text.Text == GpuStatusViewModel.Format(12.9, "V", 2));
            TestAssert.Equal(ThemeColor("ErrorBrush"), ((ISolidColorBrush)highVoltage.Foreground!).Color);
            TestAssert.Equal(ThemeColor("SuccessBrush"), ((ISolidColorBrush)PinCard("Pin 6").BorderBrush!).Color);
            TestAssert.False(thresholdsPanel.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.Text == GpuStatusViewModel.Format(12.9, "V", 2)), "Actual pin voltages belong in the pin card.");
            TestAssert.True(labels.Contains("Clocks") && labels.Contains("Temperatures") && labels.Contains("Fans")
                && !labels.Contains("Imbalance Detected"), "The snapshot must use the shared GPU layout and keep imbalance in the thresholds section.");
            TestAssert.True(Array.IndexOf(labels, "VRAM usage") < Array.IndexOf(labels, "VRAM free")
                && Array.IndexOf(labels, "VRAM free") < Array.IndexOf(labels, "Temperatures"), "VRAM free belongs directly below usage.");
            TestAssert.True(values.Contains("0 RPM (30%)") && values.Contains("900 RPM"), "Fan duty belongs with the saved RPM.");
            TestAssert.True(values.Contains("Gen 5 ×8 · 32 GT/s per lane") && values.Contains("Gen 5 ×16 · 32 GT/s per lane")
                && values.Contains("52 MiB/s") && values.Contains("669 KiB/s"), "PCIe readings must match the GPU Status display.");
            TestAssert.True(values.Contains(912d.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " mV"),
                "Core voltage must use the same units as GPU Status.");
            TestAssert.False(labels.Any(label => label?.Contains("Channel", StringComparison.Ordinal) == true),
                "Captured cards must hide channel identifiers.");
            AvaloniaControlsTests.Capture(info, screenshots, "warning-info.png");
            if (screenshots is not null)
            {
                var scroll = info.GetVisualDescendants().OfType<ScrollViewer>().Single();
                var pinTop = pinPanel.TranslatePoint(default, scroll)!.Value.Y;
                scroll.Offset = new Vector(0, Math.Max(0, pinTop - 8));
                AvaloniaControlsTests.Capture(info, screenshots, "warning-info-pins.png");
                foreach (var (heading, filename) in new[] { ("Warning thresholds", "warning-info-thresholds.png"), ("GPU status", "warning-info-gpu.png") })
                {
                    var panel = info.GetVisualDescendants().OfType<SectionPanel>().Single(item => Equals(item.Header, heading));
                    var top = panel.TranslatePoint(default, scroll)!.Value.Y;
                    scroll.Offset = new Vector(0, Math.Max(0, scroll.Offset.Y + top - 8));
                    AvaloniaControlsTests.Capture(info, screenshots, filename);
                }
                scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
                AvaloniaControlsTests.Capture(info, screenshots, "warning-info-sensors.png");
                scroll.Offset = default;
            }
            if (screenshots is not null)
            {
                info.SetRenderScaling(1.25);
                AvaloniaControlsTests.Capture(info, screenshots, "warning-info-125.png");
                info.SetRenderScaling(1.5);
                AvaloniaControlsTests.Capture(info, screenshots, "warning-info-150.png");
            }
            info.Close();
            source.SelectedItem = "NVIDIA";
            TestAssert.Equal(1, list.ItemCount);
            list.SelectedIndex = 0;
            ClickShellAction(window, "View warning info");
            AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
            var earlier = window.OwnedWindows.Single();
            var savedLimit = "≥ " + GpuStatusViewModel.FormatTemperature(81, shell.Preferences.Fahrenheit);
            AvaloniaControlsTests.PumpUntil(() => earlier.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == savedLimit));
            earlier.Close();

            source.SelectedItem = "ROG Astral";
            var clear = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Clear warning history");
            TestAssert.Equal(RightEdge((Control)clear.Parent!, window), RightEdge(clear, window));
            AvaloniaControlsTests.InvokeButton(clear);
            AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
            ClickShellAction(window.OwnedWindows.Single(), "Cancel");
            AvaloniaControlsTests.PumpUntil(() => clear.IsEnabled);
            TestAssert.Equal(0, clearRequests);
            AvaloniaControlsTests.InvokeButton(clear);
            AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
            ClickShellAction(window.OwnedWindows.Single(), "Clear warning history");
            AvaloniaControlsTests.PumpUntil(() => window.GetVisualDescendants().OfType<ContentControl>()
                .Any(control => Equals(control.Content, "Completed warning history cleared.")));
            TestAssert.Equal(1, clearRequests);
            TestAssert.Equal(1, list.ItemCount);
            TestAssert.Equal("All sources", source.SelectedItem as string);
            TestAssert.False(clear.IsEnabled, "An active incident alone cannot be cleared.");

            var wireView = incident with
            {
                Source = "wireview-pro2", Title = "WireView firmware fault", Detail = "", DeviceId = "test-wireview",
                GpuReadings = [.. readings.Where(r => r.Identity.IsGpuStatus() || r.Identity.IsGpuDiagnostic())],
                Readings =
                [
                    new(new("wireview-pro2", "test-wireview", SensorComponent.MonitorBoard, SensorMetric.Temperature, 1), SensorUnit.Celsius, 40, now),
                    new(new("wireview-pro2", "test-wireview", SensorComponent.MonitorBoard, SensorMetric.Temperature, 2), SensorUnit.Celsius, 42, now),
                    new(new("wireview-pro2", "test-wireview", SensorComponent.ExternalProbe, SensorMetric.Temperature, 1), SensorUnit.Celsius, 35, now),
                    new(new("wireview-pro2", "test-wireview", SensorComponent.MonitorBoard, SensorMetric.FaultStatus), SensorUnit.Bitmask, 0x24, now),
                    new(new("wireview-pro2", "test-wireview", SensorComponent.MonitorBoard, SensorMetric.FaultLog), SensorUnit.Bitmask, 0, now)
                ]
            };
            foreach (var active in new[] { true, false })
            {
                var report = wireView with { Readings =
                    [
                        .. wireView.Readings.Select(r => r.Identity.Metric switch
                        {
                            SensorMetric.FaultStatus => r with { Value = active ? 0x24 : 0 },
                            SensorMetric.FaultLog => r with { Value = active ? 0 : 0x24 },
                            _ => r
                        })
                    ]
                };
                var wireViewInfo = new WarningIncidentWindow("WireView Pro II", report.Title, report, shell.Preferences.Fahrenheit);
                wireViewInfo.Show();
                try
                {
                    var panels = wireViewInfo.GetVisualDescendants().OfType<SectionPanel>().ToArray();
                    var headings = panels.Select(panel => panel.Header).ToArray();
                    TestAssert.True(headings.Contains("GPU status") && headings.Contains("GPU Power Status") && headings.Contains("GPU PCIe Status"),
                        "WireView details show all GPU panels when contextual readings are saved.");
                    TestAssert.False(headings.Contains("External temperatures"), "WireView temperatures share the device readings panel.");

                    var readingsPanel = panels.Single(panel => Equals(panel.Header, "Device readings"));
                    var layout = new[]
                    {
                        "Board In temperature", "Ext. 1 temperature", "Fault Status",
                        "Board Out temperature", "Ext. 2 temperature", "Fault Log"
                    };
                    for (var i = 0; i < layout.Length; i++)
                    {
                        var card = Card(layout[i]);
                        TestAssert.Equal((i / 3, i % 3), (Grid.GetRow(card), Grid.GetColumn(card)));
                    }
                    TestAssert.Equal("Unavailable", Card("Ext. 2 temperature").GetVisualDescendants().OfType<ReadingText>().Single().Reading);
                    AssertFault("Fault Status", active);
                    AssertFault("Fault Log", !active);

                    Border Card(string label) => readingsPanel.GetVisualDescendants().OfType<TextBlock>()
                        .Single(text => text.Text == label).GetVisualAncestors().OfType<Border>().First();

                    void AssertFault(string label, bool expectedFault)
                    {
                        var card = Card(label);
                        var reading = card.GetVisualDescendants().OfType<ReadingText>().Single();
                        TestAssert.Equal(expectedFault ? "Overcurrent, Current imbalance" : "Clear", reading.Reading);
                        TestAssert.Equal(ThemeColor(expectedFault ? "ErrorBrush" : "PanelBorderBrush"),
                            ((ISolidColorBrush)card.BorderBrush!).Color);
                    }
                }
                finally { wireViewInfo.Close(); }
            }
        }
        finally { window.Close(); }

        return;

        SensorReading Pcie(SensorMetric metric, SensorUnit unit, double value) =>
            new(new("asus-astral", "test-gpu", SensorComponent.GpuPcie, metric), unit, value, now);
    }

    public static void WarningBannerKeepsDangerColors()
    {
        using var shell = CreateShell();
        var window = new ShellWindow(shell);
        window.Show();
        try
        {
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "View warnings"));
            var banner = button.GetVisualAncestors().OfType<Border>().First();
            banner.IsVisible = true;
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                window.RequestedThemeVariant = theme;
                window.MouseMove(default, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Application.Current!.TryGetResource("ErrorBrush", theme, out var errorInk);
                var ink = ((ISolidColorBrush)errorInk!).Color;
                Application.Current!.TryGetResource("ErrorSurfaceBrush", theme, out var errorSurface);
                var surface = ((ISolidColorBrush)errorSurface!).Color;
                TestAssert.Equal(surface, ((ISolidColorBrush)banner.Background!).Color);
                TestAssert.Equal(ink, ((ISolidColorBrush)banner.BorderBrush!).Color);
                CheckButton(surface, ink);
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                CheckButton(ink, surface);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                CheckButton(surface, ink);
                window.MouseUp(default, MouseButton.Left, RawInputModifiers.None);
                continue;

                void CheckButton(Color background, Color foreground)
                {
                    Dispatcher.UIThread.RunJobs();
                    TestAssert.Equal(background, ((ISolidColorBrush)button.Background!).Color);
                    TestAssert.Equal(foreground, ((ISolidColorBrush)button.Foreground!).Color);
                    TestAssert.Equal(ink, ((ISolidColorBrush)button.BorderBrush!).Color);
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    public static void ShowsFleetDashboard(string? screenshots)
    {
        var archive = new List<FleetArchiveEntry>();
        FleetArchiveQuery? selection = null;
        string? acknowledged = null;
        FleetGroup? saved = null;
        WorkstationDeployment[] deploymentRows = [];
        FleetPolicy? savedPolicy = null;
        Guid? deleted = null;
        var sent = new List<WorkstationCommand>();
        var options = new WorkstationOptions
        {
            Gpus = [new("gpu1", "Bus 01", "ROG Astral RTX 5090", 200000, 300000, 575000),
                new("gpu2", "Bus 02", "ROG Astral RTX 5090", 200000, 575000, null)],
            WireViews = [new("wireview/1234ABCD", "WW-02")],
            Defaults = new(9, 1000, 3, 25, 1000, 11.4, 12.6),
            Sources = [new("wireview-pro2", "WW-02", "WireView")],
            Profiles = [new("profile", "Render protection", "wireview-pro2", "WW-02", null, true, new(9, 1000, 3, 25, 1000, 11.4, 12.6))],
            Actions = [new(Guid.Parse("cb231612-4d15-445c-a5c6-b2e35e1a83dc"), "Simulation", 2, 5000, true)]
        };
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath.StartsWith("/fleet/deployments/") == true)
            {
                return System.Text.Json.JsonSerializer.Serialize(deploymentRows, ClientJsonContext.Default.WorkstationDeploymentArray);
            }

            if (request.RequestUri?.AbsolutePath.EndsWith("/acknowledge") == true)
            {
                acknowledged = request.RequestUri.Query;
                return "{}";
            }
            if (request.Content is System.Net.Http.Json.JsonContent { Value: FleetPolicy policy })
            {
                savedPolicy = policy.Id == Guid.Empty ? policy with { Id = Guid.NewGuid() } : policy;
                return System.Text.Json.JsonSerializer.Serialize(savedPolicy, ClientJsonContext.Default.FleetPolicy);
            }
            if (request.Content is System.Net.Http.Json.JsonContent { Value: FleetGroup group })
            {
                saved = group.Id == Guid.Empty ? group with { Id = Guid.NewGuid() } : group;
                return System.Text.Json.JsonSerializer.Serialize(saved, ClientJsonContext.Default.FleetGroup);
            }
            if (request.Method == HttpMethod.Delete && (request.RequestUri?.AbsolutePath.StartsWith("/fleet/groups/") == true ||
                request.RequestUri?.AbsolutePath.StartsWith("/fleet/policies/") == true))
            {
                deleted = Guid.Parse(request.RequestUri.Segments[^1]);
                return "{}";
            }
            if (request.Content is System.Net.Http.Json.JsonContent { Value: FleetArchiveQuery query })
            {
                selection = query;
                var all = archive.Where(x => query.Links.Contains(x.LinkId) &&
                        (query.Activity ? x.Incident?.EndedAt is not null || x.Incident is null : x.Incident is not null) &&
                        (query.CommandId is null || query.CommandId == x.Activity?.Command?.Id) &&
                        (query.IncidentId is null || query.IncidentId == x.Incident?.Id) &&
                        (query.Status is null || x.Incident?.Status == query.Status) &&
                        (query.GpuNumber is null || x.Incident?.GpuDeviceId == $"slot{query.GpuNumber}") &&
                        !(x.Cursor.Time < query.From || x.Cursor.Time >= query.Until))
                    .OrderByDescending(x => x.Cursor.Time).ToList();
                var start = query.Anchor is null ? 0 : all.FindIndex(x => x.Cursor == query.Anchor) + (query.Newer ? -FleetArchiveQuery.PageSize : 1);
                var page = new FleetArchivePage([.. all.Skip(start).Take(FleetArchiveQuery.PageSize)], start, all.Count);
                return System.Text.Json.JsonSerializer.Serialize(page, ClientJsonContext.Default.FleetArchivePage);
            }
            if (request.Content is System.Net.Http.Json.JsonContent { Value: WorkstationCommand command })
            {
                if (command.Action != WorkstationAction.ReadOptions)
                {
                    sent.Add(command);
                }
                return System.Text.Json.JsonSerializer.Serialize(new WorkstationResult(command.Id, CommandOutcome.Completed,
                    "Driver confirmed the configured limit of 300 W.", command.Action == WorkstationAction.ReadOptions ? options : null),
                    ClientJsonContext.Default.WorkstationResult);
            }
            return System.Text.Json.JsonSerializer.Serialize(new FleetStatus(new(true, ManagerEnabled: true), "BATTLESTATION"),
                ClientJsonContext.Default.FleetStatus);
        })) { BaseAddress = address });
        var frame = DashboardFixture(shell);
        shell.Dashboard.Apply(frame, shell.Preferences, frame.Timestamp);
        shell.Dashboard.Connection = "Service connected";
        var now = DateTimeOffset.UtcNow;
        var wire = new FleetSource("wireview-pro2", "WW-02", null);
        var warning = new FleetWarning("episode", wire, "gpu2", "High pin current", "P1 9.40 A · Limit 9.00 A", now.AddMinutes(-2), false)
        {
            Evidence = new(SensorUnit.Amperes, 9, 9.4, false, 1, false)
        };
        var voltage = new FleetWarning("low", wire, "gpu2", "Low pin voltage", "P4 11.24 V", now.AddMinutes(-4), false)
        {
            Evidence = new(SensorUnit.Volts, 11.5, 11.24, true, 8, false)
        };
        var core = new FleetWarning("core", new("generic-nvidia", "slot1", null), "gpu1", "High core temperature",
            "Core 83 °C", now.AddMinutes(-7), false)
        {
            Evidence = new(SensorUnit.Celsius, 80, 83, false, 0, false),
            LastNotificationAt = now.AddMinutes(-7)
        };
        var vram = new FleetWarning("vram", new("generic-nvidia", "slot2", null), "gpu2", "High VRAM temperature",
            "Memory 94 °C", now.AddMinutes(-5), false)
        {
            Evidence = new(SensorUnit.Celsius, 90, 94, false, 0, true)
        };
        static FleetMonitor Pins(FleetSource source, string name, double[] currents)
        {
            var supply = source.PluginId == "msi-psu";
            var sensors = new List<FleetSensor>();
            foreach (var (index, current) in currents.Index())
            {
                sensors.Add(new(supply ? SensorComponent.PsuPin : SensorComponent.GpuPin, SensorMetric.Current, SensorUnit.Amperes, current, index + 1));
                if (!supply)
                {
                    var volts = index == 3 && source.PluginId == "wireview-pro2" ? 11.24 : 12.02 - (0.01 * index);
                    sensors.Add(new(SensorComponent.GpuPin, SensorMetric.Voltage, SensorUnit.Volts, volts, index + 1));
                    sensors.Add(new(SensorComponent.GpuPin, SensorMetric.Power, SensorUnit.Watts, current * volts, index + 1));
                }
            }

            if (!supply)
            {
                sensors.Add(new(SensorComponent.GpuConnector, SensorMetric.Power, SensorUnit.Watts, currents.Sum() * 12, 1));
                sensors.Add(new(SensorComponent.GpuConnector, SensorMetric.Current, SensorUnit.Amperes, currents.Sum(), 1));
                sensors.Add(new(SensorComponent.GpuConnector, SensorMetric.Voltage, SensorUnit.Volts, 12, 1));
            }

            if (source.PluginId == "wireview-pro2")
            {
                sensors.Add(new(SensorComponent.GpuConnector, SensorMetric.PowerCapability, SensorUnit.Watts, 600, 1));
                sensors.Add(new(SensorComponent.MonitorBoard, SensorMetric.Temperature, SensorUnit.Celsius, 42, 1));
                sensors.Add(new(SensorComponent.MonitorBoard, SensorMetric.Temperature, SensorUnit.Celsius, 46, 2));
                sensors.Add(new(SensorComponent.ExternalProbe, SensorMetric.Temperature, SensorUnit.Celsius, 44, 1));
                sensors.Add(new(SensorComponent.ExternalProbe, SensorMetric.Temperature, SensorUnit.Celsius, 45, 2));
                sensors.Add(new(SensorComponent.MonitorBoard, SensorMetric.FaultStatus, SensorUnit.Bitmask, 8, null));
                sensors.Add(new(SensorComponent.MonitorBoard, SensorMetric.FaultLog, SensorUnit.Bitmask, 8, null));
            }

            return new(source, "gpu2", name, [.. currents.Select(v => (double?)v)], supply ? null : 12, 9) { Sensors = [.. sensors] };
        }

        var sample = new FleetTelemetry([
            new("gpu1", "RTX 5090", 386, 83, 96, 11200, 32768, 575, 91) { DeviceId = "slot1" },
            new("gpu2", "RTX 5090", 335, 73, 92, 27443, 32768, 575, 86) { DeviceId = "slot2" }
        ], [warning, voltage, core], [
            Pins(wire, "WireView 2", [9.4, 3.8, 3.2, 3.1, 3.4, 3.1]),
            Pins(new("asus-astral","slot2",null), "ROG Astral", [8.9, 3.7, 3.3, 3.1, 3.4, 3.2]),
            Pins(new("msi-psu","psu","2"), "MSI MPG Ai1300TS", [9.44, 3.8, 3.2, 3.2, 3.5, 3.3])
        ])
        {
            Inspection = new("gpu2", [
            new(SensorComponent.GpuBoard, SensorMetric.Power, SensorUnit.Watts, 335, null),
            new(SensorComponent.GpuCore, SensorMetric.Utilization, SensorUnit.Percent, 92, null),
            new(SensorComponent.GpuCore, SensorMetric.Voltage, SensorUnit.Volts, 0.975, null),
            new(SensorComponent.GpuCore, SensorMetric.Temperature, SensorUnit.Celsius, 73, null),
            new(SensorComponent.GpuMemory, SensorMetric.Temperature, SensorUnit.Celsius, 86, null),
            new(SensorComponent.GpuHotspot, SensorMetric.Temperature, SensorUnit.Celsius, 88, null),
            new(SensorComponent.GpuCore, SensorMetric.Clock, SensorUnit.Megahertz, 2750, null),
            new(SensorComponent.GpuMemory, SensorMetric.Clock, SensorUnit.Megahertz, 14001, null),
            new(SensorComponent.GpuMemory, SensorMetric.MemoryUsed, SensorUnit.Megabytes, 27443, null),
            new(SensorComponent.GpuMemory, SensorMetric.MemoryTotal, SensorUnit.Megabytes, 32768, null),
            new(SensorComponent.GpuFan, SensorMetric.FanSpeed, SensorUnit.Rpm, 1720, 1),
            new(SensorComponent.GpuFan, SensorMetric.FanSpeed, SensorUnit.Rpm, 1695, 2),
            new(SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit, SensorUnit.Watts, 575, null),
            new(SensorComponent.GpuPowerLimits, SensorMetric.DefaultPowerLimit, SensorUnit.Watts, 575, null),
            new(SensorComponent.GpuPowerLimits, SensorMetric.MaximumPowerLimit, SensorUnit.Watts, 600, null),
            new(SensorComponent.GpuPowerLimits, SensorMetric.MinimumPowerLimit, SensorUnit.Watts, 300, null),
            new(SensorComponent.GpuPerformance, SensorMetric.ActiveClockReasons, SensorUnit.Bitmask, 0, null),
            new(SensorComponent.GpuPerformance, SensorMetric.PerformanceState, SensorUnit.Count, 0, null),
            new(SensorComponent.GpuPerformance, SensorMetric.SupportedPerformanceStates, SensorUnit.Bitmask, 4357, null),
            new(SensorComponent.GpuPcie, SensorMetric.LinkGeneration, SensorUnit.Count, 5, null),
            new(SensorComponent.GpuPcie, SensorMetric.LinkWidth, SensorUnit.Count, 16, null),
            new(SensorComponent.GpuPcie, SensorMetric.MaximumSystemLinkGeneration, SensorUnit.Count, 5, null),
            new(SensorComponent.GpuPcie, SensorMetric.MaximumGpuLinkGeneration, SensorUnit.Count, 5, null),
            new(SensorComponent.GpuPcie, SensorMetric.MaximumLinkWidth, SensorUnit.Count, 16, null),
            new(SensorComponent.GpuPcie, SensorMetric.ReceiveThroughput, SensorUnit.BytesPerSecond, 195482112, null),
            new(SensorComponent.GpuPcie, SensorMetric.TransmitThroughput, SensorUnit.BytesPerSecond, 144703488, null),
            new(SensorComponent.GpuPcie, SensorMetric.ReplayCount, SensorUnit.Count, 0, null),
            new(SensorComponent.GpuPcie, SensorMetric.ReplayRolloverCount, SensorUnit.Count, 0, null)
            ])
        };
        var render = new FleetWorkstation(Guid.NewGuid(), Guid.NewGuid(), "RENDER-01", "192.168.1.42", FleetConnection.Connected,
            FleetPermissions.All & ~(FleetPermissions.Shutdown | FleetPermissions.Notifications), now, sample,
            [390,410,402,419,486,523,501,512,602,620,672,651,690,712,701,721],
            [new(Guid.NewGuid(), "High pin current", "WireView Pro II", now.AddHours(-2), now.AddMinutes(-115), "Cleared")
            {
                Evidence = warning.Evidence, DeviceId = "WW-02", GpuDeviceId = "slot2", Detail = warning.Detail
            }, new(Guid.NewGuid(), "High VRAM temperature", "NVIDIA", now.AddDays(-1), now.AddDays(-1).AddMinutes(3), "Cleared")
            {
                Evidence = vram.Evidence, GpuDeviceId = "slot1"
            }])
        {
            State = new([], [], 1, true, [], [new("slot1", 575000, 300000)], null)
        };
        var studio = new FleetWorkstation(Guid.NewGuid(), Guid.NewGuid(), "STUDIO-02", "192.168.1.24", FleetConnection.Connected,
            FleetPermissions.Monitor, now, new([new("gpu1","RTX 5090",274,65,84,VramCelsius: 78),new("gpu2","RTX 5080",186,58,72,VramCelsius: 94)],[vram],null),
            [310,301,318,384,420,431,451,410,433,416,420,426,435,460], []);
        var gaming = new FleetWorkstation(Guid.NewGuid(), Guid.NewGuid(), "GAMING-PC", "100.64.0.8", FleetConnection.Connected,
            FleetPermissions.Monitor, now, new([new("gpu1","RTX 5080",247,62,81,VramCelsius: 76)],[],null),
            [180,242,208,223,227,217,248,255,233,251,226,247], []);
        var editing = new FleetWorkstation(Guid.NewGuid(), Guid.NewGuid(), "EDIT-01", "192.168.1.12", FleetConnection.Connected,
            FleetPermissions.Monitor, now, new([new("gpu1","RTX 5070",48,38,12,VramCelsius: 46)],[],null),
            [40,43,41,49,42,43,42,48,53,49,46,48], []);
        var office = new FleetWorkstation(Guid.NewGuid(), Guid.NewGuid(), "OFFICE-PC", "192.168.1.68", FleetConnection.Offline,
            FleetPermissions.Monitor, now.AddHours(-2), null, [], [])
        {
            LastReading = new(now.AddHours(-2), [new("gpu1", "RTX 4080", 32, 34, 4, VramCelsius: 40)])
        };
        var lab = office with
        {
            LinkId = Guid.NewGuid(), MachineId = Guid.NewGuid(), Name = "LAB-03", Host = "192.168.1.63",
            Connection = FleetConnection.Connected, LastSeen = now.AddSeconds(-9),
            LastReading = new(now.AddSeconds(-9), [new("gpu1", "RTX 4090", 156, 56, 48, VramCelsius: 64)])
        };
        var dashboard = new FleetDashboard("BATTLESTATION", [render, studio, gaming, office, lab, editing],
            [new(render.LinkId, now.AddMinutes(-6), "GPU power limit applied · 300 W") { Category = "Protection" },
                new(office.LinkId, now.AddHours(-2), "Disconnected"), new(render.LinkId, now.AddHours(-3), "Connected")])
        {
            Groups =
            [
                new(Guid.NewGuid(), "Rendering Farm", [render.LinkId, studio.LinkId, lab.LinkId]),
                new(Guid.NewGuid(), "Design Studio", [studio.LinkId, editing.LinkId, office.LinkId]),
                new(Guid.NewGuid(), "Test Bench", [gaming.LinkId, lab.LinkId])
            ]
        };
        foreach (var item in render.History)
        {
            archive.Add(new(render.LinkId, new(item.StartedAt, item.Id.ToString()), Incident: item));
        }
        foreach (var pc in dashboard.Workstations)
        {
            foreach (var item in pc.Telemetry?.Warnings ?? [])
            {
                archive.Add(new(pc.LinkId, new(item.StartedAt, item.EpisodeId), Warning: item));
            }
        }
        foreach (var item in dashboard.Activity)
        {
            archive.Add(new(item.LinkId, new(item.Timestamp, item.Description), Activity: item));
        }
        for (var i = 0; i < 16; i++)
        {
            var start = now.AddDays(-2 - (i / 3)).AddHours(-(i % 3));
            var item = render.History[i % 2] with { Id = Guid.NewGuid(), StartedAt = start, EndedAt = start.AddMinutes(2) };
            archive.Add(new(render.LinkId, new(start, item.Id.ToString()), Incident: item));
        }
        var window = new ShellWindow(shell) { Width = 1340, Height = 920, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            var tab = window.GetVisualDescendants().OfType<RadioButton>().Single(item => item.Name == "FleetTab");
            TestAssert.False(tab.IsVisible, "Fleet should be hidden until the manager role is enabled.");
            window.UpdateFleet(dashboard);
            var visibleTabs = window.GetVisualDescendants().OfType<RadioButton>().Where(b => b.GroupName == "MainTabs" && b.IsVisible);
            TestAssert.Equal(tab, visibleTabs.TakeWhile(b => b.Name != "WarningsTab").Last());
            AvaloniaControlsTests.InvokeButton(tab);
            void Capture(string name)
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AvaloniaControlsTests.Capture(window, screenshots, $"fleet-{name}.png");
            }

            void Click(string text)
            {
                var control = window.GetVisualDescendants().OfType<FleetDashboardPage>().Single()
                    .GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, text) || AutomationProperties.GetName(b) == text);
                AvaloniaControlsTests.InvokeButton(control);
                window.UpdateLayout();
            }

            Capture("dashboard");
            window.Width = 1024;
            window.Height = 963;
            Capture("reference");
            window.Width = 1340;
            window.Height = 920;
            TestAssert.True(window.FleetWarningPopup is null, "Monitoring alone must not produce a popup.");
            var authorized = dashboard with
            {
                Workstations = [render with
                {
                    Permissions = render.Permissions | FleetPermissions.Notifications,
                    Telemetry = sample with { Warnings = [warning with { Notify = true }] }
                }, studio, gaming, office]
            };
            window.UpdateFleet(authorized);
            var popup = window.FleetWarningPopup ?? throw new InvalidOperationException("Missing remote warning popup.");
            popup.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(popup.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("RENDER-01") == true),
                "The notification must identify the remote workstation.");
            AvaloniaControlsTests.Capture(popup, screenshots, "fleet-popup.png");
            popup.Close();
            window.UpdateFleet(authorized);
            TestAssert.True(window.FleetWarningPopup is null, "Repeated sample reopened the dismissed episode.");
            window.UpdateFleet(dashboard);
            window.UpdateLayout();
            var page = window.GetVisualDescendants().OfType<FleetDashboardPage>().Single();
            bool Shows(string text) => page.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == text);
            TestAssert.True(Shows("94 °C") && Shows("83 °C") && Shows($"{1476:N0} W"),
                "Peaks or live totals are wrong.");
            Click("Peak VRAM");
            Capture("sort-vram");
            window.Width = 1024;
            window.Height = 963;
            Capture("reference-sort");
            var studioRow = page.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "View STUDIO-02 · Warning");
            AvaloniaControlsTests.InvokeButton(studioRow);
            Capture("overview");
            TestAssert.True(Shows("Workstation overview") && Shows("Read-only"), "The read-only overview must open before inspection.");
            Click("← Fleet");
            window.Width = 1340;
            window.Height = 920;
            window.UpdateLayout();
            string FirstRow() => page.GetVisualDescendants().OfType<Button>().Select(button => AutomationProperties.GetName(button))
                .First(name => name?.StartsWith("View ", StringComparison.Ordinal) == true && name.Contains('·'))!;
            TestAssert.Equal("View STUDIO-02 · Warning", FirstRow());
            var hotter = sample with { Gpus = [sample.Gpus[0], sample.Gpus[1] with { VramCelsius = 96 }] };
            window.UpdateFleet(dashboard with { Workstations = [render with { Telemetry = hotter }, studio, gaming, office, lab, editing] });
            window.UpdateLayout();
            TestAssert.Equal("View RENDER-01 · Warning", FirstRow());
            window.UpdateFleet(dashboard);
            window.UpdateLayout();
            ComboBox FilterBy(string name) => page.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == name);
            FilterBy("Filter by health").SelectedIndex = 3;
            Capture("stale");
            TestAssert.True(Shows("LAB-03") && !Shows("OFFICE-PC"), "Stale and offline filters were mixed.");
            FilterBy("Filter by health").SelectedIndex = 0;
            var search = page.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == "Search PC, IP or GPU");
            search.Text = "4080";
            Dispatcher.UIThread.RunJobs();
            Capture("search");
            TestAssert.True(Shows("OFFICE-PC") && !Shows("GAMING-PC"), "Search did not filter last readings.");
            var offline = page.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "View OFFICE-PC · Offline");
            AvaloniaControlsTests.InvokeButton(offline);
            Capture("offline");
            Click("← Fleet");
            Click("View warnings");
            Capture("warnings");
            FilterBy("All warnings").SelectedIndex = 3;
            Capture("temperature");
            TestAssert.True(Shows("High VRAM temperature") && Shows("High core temperature") && !Shows("Low pin voltage"),
                "Incorrect temperature filter.");
            FilterBy("All warnings").SelectedIndex = 0;
            window.Height = 1280;
            window.UpdateLayout();
            TestAssert.Equal(3, page.GetVisualDescendants().OfType<Button>().Count(b => AutomationProperties.GetName(b) == "Remote actions"));
            Click("Permissions");
            Capture("warning-permissions");
            TestAssert.Equal(15, page.GetVisualDescendants().OfType<CheckBox>().Count(c => !c.IsEnabled));
            Click("Permissions");
            Capture("auto-before");
            Click("Remote actions");
            window.Width = 1024;
            window.Height = 1050;
            Capture("warning-actions");
            window.Height = 1280;
            window.Width = 1340;
            Click("Limit GPU power");
            var scoped = window.OwnedWindows.OfType<FleetDashboardPage.RemoteActionsWindow>().Single();
            Dispatcher.UIThread.RunJobs();
            scoped.UpdateLayout();
            TestAssert.Equal(1, scoped.GetVisualDescendants().OfType<ComboBox>().Single().ItemCount);
            AvaloniaControlsTests.Capture(scoped, screenshots, "fleet-warning-limit.png");
            scoped.GetVisualDescendants().OfType<NumericUpDown>().Single().Value = 300;
            foreach (var label in new[] { "Review change", "Confirm action" })
            {
                AvaloniaControlsTests.InvokeButton(scoped.GetVisualDescendants().OfType<Button>().Single(b =>
                    Equals(b.Content, label) || AutomationProperties.GetName(b) == label));
                scoped.UpdateLayout();
            }
            TestAssert.True(sent is [{ Action: WorkstationAction.LimitPower, Target: "gpu2", WarningEpisodeId: "episode" }],
                "The power limit must be tied to the selected warning only.");
            var handledEpisode = sent.Single().WarningEpisodeId!;
            sent.Clear();
            scoped.Close();
            Dispatcher.UIThread.RunJobs();
            Click("Clear WireView faults");
            scoped = window.OwnedWindows.OfType<FleetDashboardPage.RemoteActionsWindow>().Single();
            Dispatcher.UIThread.RunJobs();
            scoped.UpdateLayout();
            TestAssert.Equal(0, scoped.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex);
            AvaloniaControlsTests.Capture(scoped, screenshots, "fleet-warning-faults.png");
            scoped.Close();
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(0, sent.Count);
            Click("Remote actions");
            window.UpdateFleet(dashboard with
            {
                Workstations = [render with { AcknowledgedEpisodes = [handledEpisode] }, studio, gaming, office, lab, editing]
            });
            Capture("auto-after");
            TestAssert.True(Shows("Acknowledged") && Shows("Low pin voltage"), "Other warnings must remain visible.");
            window.UpdateFleet(dashboard);
            window.UpdateLayout();
            Click("Details");
            Capture("warning-details");
            Click("Inspect GPU");
            TestAssert.Equal<Guid?>(render.LinkId, page.SelectedLink);
            void SelectInspectionTab(string header)
            {
                var tab = page.GetVisualDescendants().OfType<TabItem>().Single(t => Equals(t.Header, header));
                window.UpdateLayout();
                var point = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                TestAssert.True(page.GetVisualDescendants().OfType<TabItem>().Any(t => Equals(t.Header, header) && t.IsSelected),
                    "The selected inspection tab was lost after rendering.");
            }

            window.Height = 1370;
            Capture("workstation");
            var activeTabs = page.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsSelected).Select(t => t.Header).ToArray();
            TestAssert.True(activeTabs is ["GPU 2 · RTX 5090", "WireView Pro II"], "Wrong inspection tabs for the warning.");
            var readings = page.GetVisualDescendants().OfType<MetricDisplay>().ToArray();
            var fault = readings.Single(r => r.Label == "Wire overcurrent");
            var cable = readings.Single(r => r.Label == "Cable rating");
            TestAssert.True(fault.TranslatePoint(new Point(0, fault.Bounds.Height), window)!.Value.Y <= cable.TranslatePoint(default, window)!.Value.Y,
                "WireView faults must be above the connector summary.");
            Click("Remote actions");
            var remote = window.OwnedWindows.OfType<FleetDashboardPage.RemoteActionsWindow>().Single();
            Button Find(string name) => remote.GetVisualDescendants().OfType<Button>().Single(b =>
                Equals(b.Content, name) || AutomationProperties.GetName(b) == name);
            void Press(string text)
            {
                AvaloniaControlsTests.InvokeButton(Find(text));
                remote.UpdateLayout();
            }
            void Shot(string name)
            {
                Dispatcher.UIThread.RunJobs();
                remote.UpdateLayout();
                AvaloniaControlsTests.Capture(remote, screenshots, $"fleet-{name}.png");
            }
            Shot("actions");
            TestAssert.False(Find("Shut down").IsEnabled, "Shutdown was not granted.");
            Press("Manage");
            Shot("profiles");
            Press("Edit");
            Shot("edit");
            Press("Review profile");
            Press("Back");
            Press("Back");
            Press("Back");
            Press("Clear faults");
            Shot("faults");
            Press("Review change");
            Shot("clear-review");
            Press("Back");
            Press("Back");
            Press("Select action");
            Shot("safeguard");
            Press("Back");
            Press("Restore");
            var selector = remote.GetVisualDescendants().OfType<ComboBox>().Single();
            TestAssert.Equal(-1, selector.SelectedIndex);
            selector.SelectedIndex = 0;
            Shot("restore");
            Press("Back");
            Press("Set limit");
            remote.GetVisualDescendants().OfType<NumericUpDown>().Single().Value = 300;
            Shot("limit");
            Press("Review change");
            Shot("review");
            TestAssert.Equal(0, sent.Count);
            Press("Confirm action");
            TestAssert.True(sent is [{ Action: WorkstationAction.LimitPower, Target: "gpu2", Milliwatts: 300000, WarningEpisodeId: null }], "Wrong target or multiple sends.");
            Shot("result");
            remote.Close();
            Dispatcher.UIThread.RunJobs();
            window.UpdateFleet(dashboard with { Workstations = [render with { Permissions = FleetPermissions.All }] });
            window.UpdateLayout();
            Click("Remote actions");
            remote = window.OwnedWindows.OfType<FleetDashboardPage.RemoteActionsWindow>().Single();
            Press("Shut down");
            Shot("shutdown");
            Press("Back");
            TestAssert.Equal(1, sent.Count);
            remote.Close();
            window.UpdateFleet(dashboard);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var first = window.GetVisualDescendants().OfType<PinBar>().First();
            TestAssert.True(first.Classes.Contains("error"), "The warning must open the matching monitor and show the affected pin.");
            TestAssert.Equal("gpu2", page.InspectionGpuId);
            TestAssert.True(first.Comparison is not null, "Linked PSU comparison missing.");
            SelectInspectionTab("GPU Status");
            window.Height = 1320;
            Capture("gpu-status");
            SelectInspectionTab("ROG Astral");
            window.Height = 1260;
            Capture("astral");
            foreach (var active in new[] { warning, voltage })
            {
                TestAssert.True(page.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text?.Contains(active.Title, StringComparison.Ordinal) == true), $"Missing {active.Title} after switching to Astral.");
            }
            TestAssert.False(page.GetVisualDescendants().OfType<PinBar>().Any(pin => pin.Classes.Contains("error")),
                "WireView pin highlights leaked onto the Astral.");
            Click("Show pin voltage");
            Capture("astral-voltage");
            TestAssert.True(page.GetVisualDescendants().OfType<PinBar>().First().Reading.EndsWith(" V"), "Wrong pin metric.");
            Click("Show pin power");
            Capture("astral-power");
            SelectInspectionTab("MSI PSU · Connector 2");
            window.Height = 1180;
            Capture("msi");
            TestAssert.Equal($"{9.44:N2} A", window.GetVisualDescendants().OfType<PinBar>().First().Reading);
            Click("Permissions");
            window.Height = 1410;
            Capture("workstation-permissions");
            TestAssert.Equal(15, page.GetVisualDescendants().OfType<CheckBox>().Count(c => !c.IsEnabled));
            window.UpdateFleet(dashboard with { Workstations = [render with { Telemetry = null }, studio, gaming, office] });
            window.UpdateLayout();
            TestAssert.False(page.GetVisualDescendants().OfType<PinBar>().Any(), "Stale pins remain visible.");
            window.UpdateFleet(dashboard);
            window.UpdateLayout();
            Click("Permissions");
            SelectInspectionTab("GPU 1 · RTX 5090");
            TestAssert.Equal("gpu1", page.InspectionGpuId);
            window.Height = 815;
            Capture("waiting");
            TestAssert.False(page.GetVisualDescendants().OfType<PinBar>().Any(), "Another card's pins were displayed while waiting.");

            void Report(FleetTelemetry telemetry, FleetPermissions? permissions = null)
            {
                window.UpdateFleet(dashboard with
                {
                    Workstations = [render with { Telemetry = telemetry, Permissions = permissions ?? render.Permissions }, studio, gaming, office, lab, editing]
                });
                window.UpdateLayout();
            }

            var firstCard = sample with
            {
                Monitors = [],
                Inspection = new("gpu1", [
                    new(SensorComponent.GpuBoard, SensorMetric.Power, SensorUnit.Watts, 386, null),
                    new(SensorComponent.GpuCore, SensorMetric.Temperature, SensorUnit.Celsius, 83, null)
                ])
            };
            Report(firstCard);
            TestAssert.False(page.GetVisualDescendants().OfType<TabItem>().Any(tab => Equals(tab.Header, "WireView Pro II")),
                "A monitor belonging to another GPU was displayed.");
            SelectInspectionTab("GPU 2 · RTX 5090");
            Report(sample);
            SelectInspectionTab("WireView Pro II");
            Click("Show pin current");
            var livePin = page.GetVisualDescendants().OfType<PinBar>().First();
            var updated = Pins(wire, "WireView 2", [9.56, 4, 4, 4, 4, 4]);
            Report(sample with { Monitors = [updated, .. sample.Monitors!.Skip(1)] });
            TestAssert.Equal($"{9.56:N2} A", livePin.Reading);
            Report(sample with { Monitors = [.. sample.Monitors!.Skip(1)] });
            TestAssert.False(page.GetVisualDescendants().OfType<PinBar>().Any(), "A missing WireView was silently replaced.");
            Capture("disconnected-monitor");
            Report(sample with { Monitors = null, Inspection = null, Gpus = [], Warnings = [] }, FleetPermissions.History);
            TestAssert.True(page.InspectionLink is null, "Detail requested without monitoring permission.");
            Capture("access-revoked");
            TestAssert.False(page.GetVisualDescendants().OfType<PinBar>().Any(), "Pins shown after monitoring was revoked.");
            Report(sample with { HasUnassignedMonitors = true });
            Click("← Workstation overview");
            TestAssert.True(page.InspectionLink is null, "Overview still requests detail.");
            Click("Inspect GPU 2");
            TestAssert.Equal("gpu2", page.InspectionGpuId);
            SelectInspectionTab("Unassigned monitors");
            TestAssert.True(page.InspectionLink == render.LinkId && page.InspectionGpuId is null, "Expected unassigned scope.");
            Report(sample with
            {
                HasUnassignedMonitors = true, Inspection = new(null, []), Monitors = [updated with { GpuId = null }], Warnings = []
            });
            window.Height = 1310;
            Capture("unassigned");
            var unassigned = page.GetVisualDescendants().OfType<PinBar>().ToArray();
            TestAssert.True(unassigned.Length == 6 && unassigned.All(p => p.Comparison is null), "Unassigned monitor compared with unrelated PSU.");
            window.UpdateFleet(dashboard);
            Click("← Fleet");
            TestAssert.True(page.InspectionLink is null, "Leaving inspection did not release detail.");
            window.Height = 1030;
            Click("Groups");
            Capture("groups");
            TestAssert.True(Shows("Rendering Farm") && Shows($"{1181:N0} W") && Shows($"{1476:N0} W"), "Overlapping groups changed the fleet total.");
            window.Width = 740;
            window.Height = 1360;
            Capture("compact-groups");
            window.Width = 1340;
            window.Height = 890;
            Click("New group");
            var editor = page.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Text = "Review team";
            var members = page.GetVisualDescendants().OfType<CheckBox>().ToArray();
            members[0].IsChecked = members[1].IsChecked = true;
            Capture("group-create");
            Click("Create group");
            AvaloniaControlsTests.PumpUntil(() => saved?.Members.Length == 2);
            window.UpdateLayout();
            TestAssert.True(Shows("Review team"), "New group not displayed.");
            Click("Delete Review team");
            var prompt = window.OwnedWindows.Single(w => w.Title == "Delete group");
            prompt.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(prompt, screenshots, "fleet-group-delete.png");
            ClickShellAction(prompt, "Delete");
            AvaloniaControlsTests.PumpUntil(() => deleted == saved!.Id);
            window.UpdateLayout();
            Click("Edit group");
            Capture("group-edit");
            Click("Save changes");
            AvaloniaControlsTests.PumpUntil(() => saved?.Name == "Rendering Farm");
            window.UpdateLayout();
            window.Height = 920;
            Click("Rendering Farm · Workstations");
            Capture("group-workstations");
            TestAssert.True(Shows($"{1181:N0} W") && Shows("RENDER-01") && !Shows("GAMING-PC"), "Workstation scope lost.");
            Click("View warnings");
            window.Height = 1220;
            Capture("group-warnings");
            TestAssert.Equal("Rendering Farm", FilterBy("Workstation group").SelectedItem);
            window.Height = 1040;
            Click("History");
            Capture("group-history");
            TestAssert.Equal(3, selection!.Links.Length);
            Click("Older");
            window.Height = 1140;
            Capture("history-older");
            TestAssert.True(selection.Anchor is not null && !selection.Newer, "Missing older page cursor.");
            Click("Newer");
            TestAssert.True(selection.Newer, "Missing newer page cursor.");
            FilterBy("Workstation").SelectedIndex = 1;
            window.UpdateLayout();
            FilterBy("GPU").SelectedIndex = 2;
            window.UpdateLayout();
            FilterBy("Status").SelectedIndex = 2;
            window.UpdateLayout();
            FilterBy("Date range").SelectedIndex = 5;
            window.Height = 1150;
            Capture("history-dates");
            window.Width = 740;
            window.Height = 1380;
            Capture("compact-history");
            window.Width = 1340;
            window.Height = 1150;
            TestAssert.True(selection is { Links.Length: 1, GpuNumber: 2, Status: "Cleared", From: not null, Until: not null, Anchor: null },
                "Filter did not reset paging or select local dates.");
            Click("Reset");
            Click("Activity");
            Capture("group-activity");
            FilterBy("Workstation group").SelectedIndex = 0;
            window.UpdateLayout();
            Click("History");
            window.Height = 1110;
            Capture("history");
            Click("Details");
            window.Height = 1210;
            Capture("incident");
            window.Height = 1010;
            Click("Activity");
            Capture("activity");
            window.Height = 1180;
            Click("Older");
            Capture("activity-older");
            Click("View incident");
            Capture("activity-incident");
            TestAssert.True(Shows(warning.Detail), "Activity did not open the correct incident.");
            Click("Activity");
            Click("View warning");
            Capture("activity-link");
            TestAssert.True(Shows(warning.Detail), "Warning event did not open the matching warning.");
            Click("Workstations");
            FilterBy("Workstation group").SelectedIndex = 4;
            Capture("ungrouped");
            TestAssert.True(!Shows("RENDER-01") && !Shows("GAMING-PC"), "Grouped PCs appeared in Ungrouped.");
            FilterBy("Workstation group").SelectedIndex = 0;
            window.UpdateLayout();
            page.GetVisualDescendants().OfType<TextBox>().Single(box => box.PlaceholderText == "Search PC, IP or GPU").Text = "";
            Dispatcher.UIThread.RunJobs();
            window.Width = 740;
            window.Height = 1460;
            Capture("compact");
            Click("Warnings");
            Capture("compact-warnings");

            window.Width = 1340;
            window.Height = 1250;
            var trace = new FleetCommandTrace(Guid.NewGuid(), WorkstationAction.LimitPower, now.AddMinutes(-1))
            {
                InterruptedAt = now.AddSeconds(-58), Outcome = CommandOutcome.Unconfirmed
            };
            var action = new FleetActivity(render.LinkId, trace.RequestedAt, "Limit GPU power · 300 W")
            {
                Command = trace, Category = "Command", GpuId = "gpu2"
            };
            var pending = render with
            {
                Permissions = render.Permissions | FleetPermissions.Notifications,
                State = render.State! with { ShutdownAt = DateTimeOffset.UtcNow.AddSeconds(127) },
                UnconfirmedCommand = action
            };
            var lost = gaming with { MissingDevices = ["Device lost · WireView Pro II · WW-03", "Missing GPU · RTX 5080 · Bus 04"] };
            var fleet = dashboard with { Workstations = [pending, studio, lost, office, lab, editing] };
            window.UpdateFleet(fleet);
            Capture("notices");
            Click("Workstations");
            Capture("attention");
            TestAssert.True(Shows("Attention"), "A missing GPU was reported as healthy.");
            Click("Warnings");
            Click("Acknowledge");
            AvaloniaControlsTests.PumpUntil(() => acknowledged == "?episode=episode");
            pending = pending with { AcknowledgedEpisodes = [warning.EpisodeId] };
            fleet = fleet with { Workstations = [pending, studio, lost, office, lab, editing] };
            window.UpdateFleet(fleet);
            window.Height = 1460;
            Click("Show details");
            Capture("monitoring");
            var unavailable = editing with
            {
                State = new([], ["msi-psu"], 1, false, [], [], null) { WarningStateUnavailable = true }
            };
            window.UpdateFleet(fleet with { Workstations = [pending, studio, lost, office, lab, unavailable] });
            Capture("protection");
            TestAssert.True(Shows("Monitoring issues · 6"), "Protection status or plugin issue missing.");
            window.UpdateFleet(fleet);
            window.UpdateLayout();
            TestAssert.True(Shows("Acknowledged") && Shows("High pin current") && Shows("Monitoring issues · 4"),
                "Acknowledged warning disappeared or device loss was not shown.");
            Click("Hide details");
            Click("Send test");
            AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.OfType<WarningUI.WarningPopup>().Any());
            var testPopup = window.OwnedWindows.OfType<WarningUI.WarningPopup>().Single();
            testPopup.UpdateLayout();
            AvaloniaControlsTests.Capture(testPopup, screenshots, "fleet-test.png");
            TestAssert.True(sent.Last().Action == WorkstationAction.SendTest && testPopup.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text == "Test notification"), "Expected a distinct notification test.");
            testPopup.Close();
            window.Height = 1260;
            Click("View PC");
            Capture("notice-overview");
            Click("← Fleet");
            archive.Add(new(render.LinkId, new(action.Timestamp, "cmd"), Activity: action));
            window.Height = 970;
            Click("Command details");
            Capture("unconfirmed");
            TestAssert.True(selection?.CommandId == trace.Id && selection.Links.Single() == pending.LinkId, "Wrong command selected.");
            action = action with { Command = trace with { ConfirmedAt = now, Outcome = CommandOutcome.Completed } };
            archive[^1] = archive[^1] with { Activity = action };
            window.UpdateFleet(fleet with { ArchiveChanges = 1, Workstations = [pending with { UnconfirmedCommand = null }, studio, lost, office, lab, editing] });
            Capture("recovered");
            TestAssert.True(Shows("Completed") && page.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text?.Contains("Recovered from the agent") == true), "Command outcome did not refresh.");
            window.Width = 740;
            window.Height = 1280;
            Capture("compact-recovered");
            Click("Reset");
            window.Width = 1340;
            window.Height = 1110;
            Capture("commands");
            Click("Warnings");
            window.UpdateFleet(authorized with { Workstations = [authorized.Workstations[0] with
            {
                AcknowledgedEpisodes = ["different"],
                Telemetry = sample with { Warnings = [warning with { EpisodeId = "different", Notify = true }] }
            }] });
            TestAssert.True(window.FleetWarningPopup is null, "Acknowledged episode produced a popup.");
            window.Width = 1340;
            window.Height = 1150;
            var rendering = new FleetGroup(Guid.NewGuid(), "Rendering Farm", [render.LinkId]);
            var overnight = new FleetGroup(Guid.NewGuid(), "Night Rendering", [render.LinkId]);
            var defaults = new FleetPolicy { Name = "Fleet temperature limits", Id = Guid.NewGuid(),
                Mode = PolicyMode.Managed, Settings = [new(PolicySetting.Core, 85, true), new(PolicySetting.Memory, 90, true)] };
            var groupPolicy = defaults with { Name = "Render protection", Id = Guid.NewGuid(), GroupId = rendering.Id,
                Mode = PolicyMode.Enforced, Model = "RTX 5090", Settings = [new(PolicySetting.Core, 80)] };
            var nightPolicy = groupPolicy with { Name = "Overnight limits", Id = Guid.NewGuid(), GroupId = overnight.Id,
                Settings = [new(PolicySetting.Core, 75)] };
            var connectorPolicy = groupPolicy with { Name = "Connector protection", Id = Guid.NewGuid(),
                Hardware = PolicyHardware.WireView, Settings = [new(PolicySetting.Current, 9.2), new(PolicySetting.ReducePower, 1),
                    new(PolicySetting.PowerWatts, 300), new(PolicySetting.AutoRestore, 1)] };
            var policyFleet = dashboard with
            {
                Groups = [rendering, overnight],
                Policies = [defaults, groupPolicy, nightPolicy, connectorPolicy],
                Workstations = [render with { State = render.State! with { PolicyTargets =
                [
                    new(null, null, null, null, "Workstation", null, false, [new(PolicySetting.LogDays, 7)]),
                    new("generic-nvidia", "gpu1", null, "gpu1", "ROG Astral RTX 5090", "RTX 5090", true,
                        [new(PolicySetting.Core, 85), new(PolicySetting.Memory, 90)]) { Owner = "Local GPU defaults" },
                    new("generic-nvidia", "gpu2", null, "gpu2", "Gigabyte RTX 5090", "RTX 5090", false,
                        [new(PolicySetting.Core, 82), new(PolicySetting.Memory, 90)]) { Owner = "Local GPU override" },
                    new("wireview-pro2", "meter", null, "gpu2", "WireView Pro II · WW-02", "RTX 5090", false,
                        [new(PolicySetting.Current, 9), new(PolicySetting.ReducePower, 0)]) { Owner = "WireView profile" }
                ] } }]
            };
            window.UpdateFleet(policyFleet);
            Click("Workstations");
            Capture("policy-workstations");
            Click("Warnings");
            Click("Details");
            Click("Inspect GPU");
            window.Height = 1580;
            Capture("policy-gpu-inspection");
            Click("← Workstation overview");
            Click("← Fleet");
            Click("Workstations");
            Click("View RENDER-01 · Warning");
            window.Height = 1500;
            Capture("policy-pc");
            Click("Review policies");
            window.Height = 1700;
            Capture("policy-effective");
            Click("Next");
            window.Height = 1150;
            Capture("policy-effective-reactions");
            Click("Previous");
            Click("Conflicts only");
            window.Height = 1150;
            Capture("policy-conflicts");
            TestAssert.True(Shows("Unresolved") && Shows("82 °C") && Shows("Overridden"), "Missing conflict or current value.");
            Click("Edit Overnight limits");
            Capture("policy-field-conflict");
            page.GetVisualDescendants().OfType<NumericUpDown>().First().Value = 80;
            Click("Preview");
            Capture("policy-resolved");
            TestAssert.False(Shows("Unresolved"), "Equal proposed values still conflict.");
            Click("Back to editor");
            Click("Save policy");
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(savedPolicy is { Settings: [{ Value: 80 }] }, "Edited policy did not save.");
            Capture("policy-saved");
            Click("Delete Overnight limits");
            var deletePolicy = window.OwnedWindows.Single(w => w.Title == "Delete policy");
            deletePolicy.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(deletePolicy, screenshots, "fleet-policy-delete.png");
            ClickShellAction(deletePolicy, "Delete");
            AvaloniaControlsTests.PumpUntil(() => deleted == nightPolicy.Id);
            Dispatcher.UIThread.RunJobs();
            Click("Workstations");
            window.UpdateFleet(policyFleet);
            Click("Policies");
            Capture("policies");
            Click("Conflicts only");
            Capture("policy-filter");
            Click("Show all");
            Click("Create policy");
            Capture("policy-new");
            page.GetVisualDescendants().OfType<TextBox>().Single(b => b.PlaceholderText == "Policy name").Text = "GPU protection";
            FilterBy("Management mode").SelectedIndex = 2;
            Click("Use RTX Lens defaults");
            Capture("policy-general");
            Click("Assignments");
            FilterBy("Assignment").SelectedIndex = 3;
            Capture("policy-assignment");
            foreach (var section in new[] { "Connector warnings", "GPU temperatures", "Notifications", "Reactions", "Monitoring", "Retention" })
            {
                Click(section);
                Capture("policy-" + section.Split(' ')[0].ToLowerInvariant());
            }
            Click("Cancel");
            Click("Create policy");
            FilterBy("Copy settings from workstation").SelectedIndex = 1;
            Click("Save policy");
            TestAssert.True(Shows("Enter a policy name of up to 64 characters and a description of up to 256."), "Blank name accepted.");
            Click("Cancel");
            Click("Duplicate");
            Capture("policy-copy");
            Click("Cancel");
            var station = policyFleet.Workstations.Single();
            window.UpdateFleet(policyFleet with { Policies = [groupPolicy], Workstations = [station with { Permissions = FleetPermissions.Monitor }] });
            Click("Review settings");
            TestAssert.True(Shows("Enforcement permission required"), "Missing agent guard.");
            Capture("policy-blocked");
            window.UpdateFleet(policyFleet with { Policies = [groupPolicy with { Mode = PolicyMode.MonitorOnly },
                connectorPolicy with { Hardware = PolicyHardware.Msi, Connector = "2" }] });
            Capture("policy-unmatched");
            TestAssert.True(Shows("Differs"), "Monitor only did not compare the two settings.");
            window.UpdateFleet(policyFleet with { Policies = [defaults], Workstations = [station with { Connection = FleetConnection.Offline, Telemetry = null, StateReportedAt = now }] });
            window.UpdateLayout();
            TestAssert.True(Shows("Awaiting live confirmation"), "Offline PC appeared current.");
            window.Height = 1450;
            Capture("policy-offline");
            window.UpdateFleet(policyFleet with { Policies = [defaults] });
            window.UpdateLayout();
            page.GetVisualDescendants().OfType<CheckBox>().First(c => Equals(c.Content, "Simulate a local override")).IsChecked = true;
            window.UpdateLayout();
            page.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsVisible).Value = 72;
            TestAssert.True(Shows("Local override · 72 °C"), "Permitted override did not take precedence.");
            Capture("policy-override");
            window.UpdateFleet(policyFleet with { Policies = [defaults with { Settings = [new(PolicySetting.Core, 85)], Mode = PolicyMode.CopyOnce }] });
            Capture("policy-once");
            Click("Back to policies");
            window.UpdateFleet(policyFleet);
            window.Width = 740;
            window.Height = 1480;
            Capture("policy-compact");
            window.Width = 1340;
            window.Height = 1020;
            var pcs = Enumerable.Range(1, 5).Select(i => station with
            {
                LinkId = Guid.NewGuid(), Name = $"RENDER-{i:00}", Permissions = FleetPermissions.All,
                Connection = i == 4 ? FleetConnection.Offline : FleetConnection.Connected,
                Telemetry = i == 4 ? null : sample with { Gpus = [sample.Gpus[0] with { CoreCelsius = i == 3 ? 83 : 68 }], Warnings = i == 3 ? [core] : [] },
                State = station.State! with { PolicyTargets = [station.State.PolicyTargets[1] with
                {
                    Model = i == 5 ? "RTX 4080" : "RTX 5090",
                    Values = [new(PolicySetting.Core, 85), new(PolicySetting.Memory, 90)]
                }] }
            }).ToArray();
            var batch = policyFleet with { Workstations = pcs, Policies = [groupPolicy with { GroupId = null }] };
            var plans = DeploymentPreview.Review(batch);
            TestAssert.True(plans.Length == 5 && plans.Count(p => p.Blocker is null) == 4 && plans[3].Offline &&
                plans[4].Blocker is not null, "Offline and incompatible GPU selection changed.");
            window.UpdateFleet(batch);
            window.Height = 1100;
            Click("Deploy all");
            Dispatcher.UIThread.RunJobs();
            var review = window.OwnedWindows.Single(w => w.Title == "Review deployment");
            TestAssert.Equal(2, review.GetVisualDescendants().OfType<CheckBox>().Count(c => c.IsChecked == true));
            AvaloniaControlsTests.Capture(review, screenshots, "fleet-deployment-review.png");
            review.Close();
            var batchId = Guid.NewGuid();
            var rows = plans.Take(4).Select((p,i) => new WorkstationDeployment(batchId, p.LinkId, p.Name,
                "Render protection", now, now, p.Changes, new string('A', 64),
                i == 3 ? DeploymentStatus.Pending : i == 2 ? DeploymentStatus.Blocked : DeploymentStatus.Applied,
                i == 3 ? "Awaiting reconnect" : i == 2 ? "Enforcement permission required" : "Agent validated and applied the settings")
                { CanRollback = i < 2 }).ToArray();
            pcs[0] = pcs[0] with { State = pcs[0].State! with { AppliedPolicy =
                new(batchId, rows[0].Checksum, now, [new(rows[0].Changes[0], null)]),
                PolicyTargets = [pcs[0].State!.PolicyTargets[0] with { Values = [new(PolicySetting.Core, 80)] }] } };
            deploymentRows = rows;
            window.UpdateFleet(batch with { Deployments = [.. rows.Select(r => r with { Changes = [] })] });
            Click("Deployments");
            Capture("deployments");
            Click("Details");
            AvaloniaControlsTests.PumpUntil(() => Shows("In sync"));
            window.Height = 1350;
            Capture("deployment-details");
            Click("Retry");
            Dispatcher.UIThread.RunJobs();
            var retry = window.OwnedWindows.Single(w => w.Title == "Retry");
            AvaloniaControlsTests.Capture(retry, screenshots, "fleet-deployment-retry.png");
            retry.Close();
            Click("Cancel deployment");
            Dispatcher.UIThread.RunJobs();
            var cancelQueue = window.OwnedWindows.Single(w => w.Title == "Cancel deployment");
            AvaloniaControlsTests.Capture(cancelQueue, screenshots, "fleet-deployment-cancel.png");
            cancelQueue.Close();
            Click("Roll back");
            Dispatcher.UIThread.RunJobs();
            var rollback = window.OwnedWindows.Single(w => w.Title == "Roll back");
            AvaloniaControlsTests.Capture(rollback, screenshots, "fleet-deployment-rollback.png");
            rollback.Close();
            Click("All deployments");
            Click("View policies");
            Click("Review settings");
            Capture("deployment-owner");
            Click("Back to policies");
            ClickShellAction(window, "Manage PCs");
            window.UpdateLayout();
            TestAssert.True(window.GetVisualDescendants().OfType<FleetView>().Any(), "Manage PCs did not open Fleet configuration.");
            AvaloniaControlsTests.InvokeButton(tab);
        }
        finally
        {
            window.Close();
        }
    }

    public static void ShowsFleetEnrollment(string? screenshots)
    {
        const string key = "ED18B328A512902F";
        var peer = new FleetPeer(Guid.NewGuid(), Guid.NewGuid(), "STUDIO-02", "192.168.1.42", 59277,
            key, FleetPermissions.Monitor, FleetConnection.Connected);
        var manager = new FleetStatus(new(true, ManagerEnabled: true, DiscoveryEnabled: true)
        {
            AddressMode = ManagerAddressMode.Custom, AdvertisedHost = "battlestation.ddns.net"
        }, "BATTLESTATION")
        {
            Listening = true,
            Agents = [peer, peer with { LinkId = Guid.NewGuid(), Name = "RENDER-01", Host = "100.64.0.8",
                Permissions = FleetPermissions.Monitor | FleetPermissions.History | FleetPermissions.Notifications },
                peer with { LinkId = Guid.NewGuid(), Name = "OFFICE-PC", Host = "192.168.1.57",
                    Connection = FleetConnection.Offline, LastSeen = DateTimeOffset.Now.AddHours(-2) }]
        };
        var agent = new FleetStatus(new(true, AgentEnabled: true), peer.Name)
        {
            Fingerprint = key,
            Safeguards = [new(Guid.Parse("cb231612-4d15-445c-a5c6-b2e35e1a83dc"), "Simulation", 2, 5000, true)]
        };
        Capture(new(new(), manager.Name), "fleet-off.png");
        Capture(manager, "fleet-manager.png");
        Capture(manager with
        {
            Options = manager.Options with { AgentEnabled = true },
            Fingerprint = "F024A755B175EE3F",
            Manager = peer with { Name = "MAIN-OFFICE", Host = "192.168.1.10", Connection = FleetConnection.Connected }
        }, "fleet-both.png");
        Capture(agent, "fleet-join.png");
        Capture(agent with { Manager = peer with { Name = manager.Name, Host = "192.168.1.40", Connection = FleetConnection.Pending, ComparisonCode = "482716" } }, "fleet-pending.png");
        Capture(agent with { Manager = peer with { Name = manager.Name, Host = "192.168.1.40", Connection = FleetConnection.Connected } },
            "fleet-permissions.png");
        var gpu = new DeploymentTarget("generic-nvidia", "gpu1", null, "gpu1");
        Capture(agent with
        {
            Manager = peer with { Name = manager.Name, Host = "192.168.1.40", Connection = FleetConnection.Connected, Permissions = FleetPermissions.All },
            AppliedPolicy = new(Guid.NewGuid(), new string('A', 64), DateTimeOffset.UtcNow,
            [
                new(new(gpu, "ROG Astral RTX 5090", PolicySetting.Core, 85, 80, "Render protection", PolicyMode.Enforced, false), null),
                new(new(gpu, "ROG Astral RTX 5090", PolicySetting.Memory, 90, 85, "VRAM limits", PolicyMode.Managed, true), 82)
            ])
        }, "fleet-managed-settings.png");

        Capture(manager with { Agents = [peer with { Connection = FleetConnection.Pending, ComparisonCode = "482716" }] },
            "fleet-approval.png");

        void Capture(FleetStatus status, string file)
        {
            var clears = 0;
            var unpaired = new List<string>();
            var invitation = new EnrollmentInvitation("preview", DateTimeOffset.UtcNow.AddMinutes(10));
            using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(request =>
            {
                if (request.Method == HttpMethod.Delete && request.RequestUri?.AbsolutePath is { } path &&
                    path.StartsWith("/fleet/workstations/", StringComparison.Ordinal))
                {
                    unpaired.Add(path);
                    return "";
                }
                if (request.RequestUri?.AbsolutePath == "/fleet/storage" && request.Method == HttpMethod.Delete)
                {
                    clears++;
                    return "";
                }
                if (request.RequestUri?.AbsolutePath == "/fleet/roles")
                {
                    var options = (FleetManagementOptions)((System.Net.Http.Json.JsonContent)request.Content!).Value!;
                    status = status with
                    {
                        Options = options, Listening = options.ManagerEnabled,
                        InvitationExpires = options.DiscoveryEnabled == status.Options.DiscoveryEnabled ? status.InvitationExpires : null
                    };
                    return "";
                }
                if (request.RequestUri?.AbsolutePath == "/configuration")
                {
                    var configuration = new ServiceConfiguration { FleetManagement = status.Options };
                    return System.Text.Json.JsonSerializer.Serialize(new ConfigurationSnapshot(2, configuration),
                        ClientJsonContext.Default.ConfigurationSnapshot);
                }
                if (request.RequestUri?.AbsolutePath == "/fleet/discovery")
                {
                    FleetEndpoint[] endpoints = [new(manager.Name, "192.168.1.24", 59277, new string('A', 64), Guid.NewGuid())];
                    return System.Text.Json.JsonSerializer.Serialize(endpoints, ClientJsonContext.Default.FleetEndpointArray);
                }
                if (request.RequestUri?.AbsolutePath == "/fleet/invitation")
                {
                    status = status with { InvitationExpires = invitation.Expires };
                    return System.Text.Json.JsonSerializer.Serialize(invitation, ClientJsonContext.Default.EnrollmentInvitation);
                }
                return System.Text.Json.JsonSerializer.Serialize(status, ClientJsonContext.Default.FleetStatus);
            })) { BaseAddress = address });
            var view = new FleetView(shell);
            var window = new Window { Width = 1080, Height = 1280, Content = new Border { Padding = new Thickness(18), Child = view },
                RequestedThemeVariant = ThemeVariant.Dark };
            window.Show();
            try
            {
                AvaloniaControlsTests.PumpUntil(() => window.GetVisualDescendants().OfType<TextBlock>()
                    .Any(block => block.Text?.StartsWith(status.Name + "  ·", StringComparison.Ordinal) == true));
                Dispatcher.UIThread.RunJobs();
                IEnumerable<T> All<T>() where T : Control => view.GetVisualDescendants().OfType<T>().Where(t => t.IsEffectivelyVisible);
                Button Action(string name) => All<Button>().First(b => AutomationProperties.GetName(b) == name);
                bool Ready(string name) => All<Button>().Any(b => AutomationProperties.GetName(b) == name && b.IsEffectivelyEnabled);
                bool HasFeedback(string header, string message) => All<SectionPanel>()
                    .Single(panel => Equals(panel.Header, header)).GetVisualDescendants().OfType<ContentControl>()
                    .Any(c => c.IsVisible && c.Content is string text && text.StartsWith(message, StringComparison.Ordinal));
                void Screenshot(string name)
                {
                    Dispatcher.UIThread.RunJobs();
                    foreach (var button in All<Button>().Where(b => AutomationProperties.GetName(b) is
                        "Unpair" or "Decline" or "Cancel request" or "Clear permanently"))
                    {
                        TestAssert.Equal(AutomationProperties.GetName(button), button.Content as string);
                        CheckBrush("ErrorBrush", button.BorderBrush);
                        CheckBrush("InsetBrush", button.Background);
                        CheckBrush("TextBrush", button.Foreground);
                    }

                    void CheckBrush(string key, IBrush? actual)
                    {
                        Application.Current!.TryGetResource(key, window.ActualThemeVariant, out var expected);
                        TestAssert.Equal(((ISolidColorBrush)expected!).Color, ((ISolidColorBrush)actual!).Color);
                    }

                    var last = All<SectionPanel>().Last();
                    window.Height = Math.Ceiling(last.TranslatePoint(new Point(), window)!.Value.Y + last.Bounds.Height + 20);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaControlsTests.Capture(window, screenshots, name);
                    window.Height = 1280;
                    Dispatcher.UIThread.RunJobs();
                }

                if (status.Manager?.Connection == FleetConnection.Connected)
                {
                    var controls = All<ToggleSwitch>().Where(t => AutomationProperties.GetName(t) != "Allow LAN discovery during pairing").ToArray();
                    TestAssert.Equal(15, controls.Length);
                    if (file != "fleet-managed-settings.png")
                    {
                        TestAssert.Equal("View live readings", AutomationProperties.GetName(controls.Single(t => t.IsChecked == true)));
                    }

                    TestAssert.False(Ready("Save permissions"), "Unchanged permissions can be saved.");
                }
                if (file == "fleet-manager.png")
                {
                    var remove = Action("Unpair RENDER-01");
                    var permissions = All<Button>().Where(b => AutomationProperties.GetName(b) == "Permissions").ElementAt(1);
                    foreach (var button in new[] { remove, Action("Clear storage") })
                    {
                        TestAssert.True(button.Content is PathIcon, "Fleet removal actions must be icon-only buttons.");
                        TestAssert.Equal(permissions.CornerRadius, button.CornerRadius);
                        TestAssert.Equal(button.Bounds.Height, button.Bounds.Width);
                        TestAssert.Equal(permissions.Bounds.Height, button.Bounds.Height);
                        TestAssert.True(button.Classes.Contains("error-action"), "The trash icon must use the error theme.");
                    }

                    TestAssert.True(permissions.Parent is Panel row && row.Children.IndexOf(remove) == row.Children.IndexOf(permissions) + 1,
                        "Unpair should follow Permissions on the same row.");
                    Screenshot("fleet-manager-collapsed.png");
                    remove.Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
                    var prompt = window.OwnedWindows.OfType<Window>().Single();
                    TestAssert.True(prompt.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("RENDER-01") == true),
                        "Confirmation did not identify the workstation.");
                    TestAssert.Equal(0, unpaired.Count);
                    AvaloniaControlsTests.Capture(prompt, screenshots, "fleet-unpair.png");
                    AvaloniaControlsTests.InvokeButton(prompt.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Cancel"));
                    AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 0);
                    TestAssert.Equal(0, unpaired.Count);
                    permissions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    var rights = All<CheckBox>().ToArray();
                    TestAssert.Equal(15, rights.Length);
                    TestAssert.Equal(3, rights.Count(t => t.IsChecked == true));
                    TestAssert.True(rights.All(t => !t.IsEffectivelyEnabled), "A manager can change agent permissions.");
                }
                if (file == "fleet-join.png")
                {
                    Action("Search LAN").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => All<TextBlock>().Any(b => b.Text == "Managers on your LAN"));
                }
                Screenshot(file);
                if (file == "fleet-off.png")
                {
                    Action("Start pairing").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => Ready("Enable LAN discovery"));
                    TestAssert.True(Ready("Copy invitation") && !status.Options.DiscoveryEnabled, "Private pairing should start without advertising.");
                    Screenshot("fleet-private.png");
                    Action("Enable LAN discovery").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => All<TextBlock>().Any(b => b.Text == "Ready for LAN search"));
                    TestAssert.True(status.Options.DiscoveryEnabled && Ready("Copy invitation"), "LAN pairing did not restart.");
                    Screenshot("fleet-lan.png");
                }
                if (file == "fleet-managed-settings.png")
                {
                    Action("Unpair").Command!.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    var disconnect = window.OwnedWindows.Single(w => w.Title == "Disconnect manager");
                    AvaloniaControlsTests.Capture(disconnect, screenshots, "fleet-restore-on-leave.png");
                    disconnect.Close();
                }
                if (file == "fleet-permissions.png")
                {
                    var history = All<ToggleSwitch>().Single(t => AutomationProperties.GetName(t) == "View warning history");
                    history.IsChecked = true;
                    TestAssert.True(Ready("Save permissions"), "The agent cannot grant access.");
                    history.IsChecked = false;
                    TestAssert.False(Ready("Save permissions"), "Discarded permission changes are dirty.");
                    All<ToggleSwitch>().Single(t => AutomationProperties.GetName(t) == "Run approved actions").IsChecked = true;
                    All<CheckBox>().Single(b => b.Content is string text && text.StartsWith("Simulation")).IsChecked = true;
                    Screenshot("fleet-agent-actions.png");
                }
                if (file == "fleet-manager.png")
                {
                    TestAssert.False(Ready("Save retention"), "Unchanged retention was dirty.");
                    var days = All<SectionPanel>().Single(panel => Equals(panel.Header, "Fleet storage"))
                        .GetVisualDescendants().OfType<NumericUpDown>().Single();
                    days.Value = 14;
                    TestAssert.True(Ready("Save retention"), "Storage change was ignored.");
                    Screenshot("fleet-retention.png");
                    Action("Save retention").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => HasFeedback("Fleet storage", "Fleet retention saved."));
                    TestAssert.Equal(14, status.Options.RetentionDays);
                    Screenshot("fleet-retention-saved.png");
                    Action("Clear storage").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => Ready("Clear permanently"));
                    Screenshot("fleet-storage-confirm.png");
                    Action("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    TestAssert.Equal(0, clears);
                    Action("Clear storage").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => Ready("Clear permanently"));
                    Action("Clear permanently").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => HasFeedback("Fleet storage", "Fleet storage cleared."));
                    TestAssert.Equal(1, clears);
                    Screenshot("fleet-storage-cleared.png");
                    Action("Hide permissions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    Action("Add a PC").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => Ready("Copy invitation"));
                    TestAssert.True(Ready("Cancel pairing"), "Cancel is unavailable.");
                    Action("Copy invitation").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => HasFeedback("Managed workstations", "Invitation copied."));
                    Screenshot("fleet-invitation.png");
                    Action("Connect to a manager").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => Ready("Request pairing"));
                    TestAssert.True(Ready("Copy invitation"), "Enabling Agent lost the invitation.");
                    Action("Request pairing").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => HasFeedback("Connect to a manager", "Paste a complete"));
                    TestAssert.True(HasFeedback("Managed workstations", "Invitation copied."), "Agent errors replaced the manager feedback.");
                    Screenshot("fleet-alerts.png");
                    Action("Unpair OFFICE-PC").Command!.Execute(null);
                    AvaloniaControlsTests.PumpUntil(() => window.OwnedWindows.Count == 1);
                    var confirm = window.OwnedWindows.OfType<Window>().Single();
                    AvaloniaControlsTests.InvokeButton(confirm.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Unpair"));
                    AvaloniaControlsTests.PumpUntil(() => unpaired.Count != 0);
                    TestAssert.Equal($"/fleet/workstations/{manager.Agents[2].LinkId}", unpaired.Single());
                }
            }
            finally
            {
                window.Close();
            }
        }
    }

    public static void EditsPerGpuTemperatures(string? screenshotDirectory)
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        shell.Configuration.Receive(new ConfigurationSnapshot(1, new ServiceConfiguration
        {
            Plugins = new Dictionary<string, PluginSettings> { ["generic-nvidia"] = new() }
        }));
        shell.Configuration.SetNvidiaDevices([new("gpu-1", "GeForce RTX 5090", "0"), new("gpu-2", "GeForce RTX 5090", "1")]);
        var view = new WarningsConfigurationView(shell);
        var window = new Window { Width = 980, Height = 560, Content = view, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            ((TabControl)view.Content!).SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var picker = Find<ComboBox>("GPU");
            picker.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Find<ToggleSwitch>("Override default temperature warnings").SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Find<ToggleSwitch>("Customize notifications for this GPU").SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Find<NumericUpDown>("Core warning threshold (°C)").SetCurrentValue(NumericUpDown.ValueProperty, 76m);
            Dispatcher.UIThread.RunJobs();
            var profiles = shell.Configuration.NvidiaWarnings!.Build().TemperatureOverrides;
            TestAssert.Equal(76d, profiles["gpu-2"].CoreC);
            TestAssert.True(profiles.Count == 1 && profiles["gpu-2"].Notifications is not null, "Only GPU 2 has custom settings.");
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "multi-temperature.png");
            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(false, Find<ToggleSwitch>("Override default temperature warnings").IsChecked);
        }
        finally
        {
            window.Close();
        }

        T Find<T>(string name) where T : Control => view.GetVisualDescendants().OfType<T>().Single(item => AutomationProperties.GetName(item) == name);
    }

    public static void EditsExistingPluginConfigurationModel(string? screenshotDirectory)
    {
        using var shell = CreateShell();
        shell.Configuration.Receive(new ConfigurationSnapshot(1, new ServiceConfiguration
        {
            Plugins = new Dictionary<string, PluginSettings>
            {
                ["wireview-pro2"] = new(),
                ["generic-nvidia"] = new(),
                ["asus-astral"] = new(),
                ["msi-psu"] = new()
            },
            Monitoring = new MonitoringOptions
            {
                ConnectorProfiles = new ConnectorProfiles
                {
                    Version = 1,
                    Profiles =
                    [
                        new ConnectorSourceProfile
                        {
                            Id = "automatic",
                            Name = "Automatic",
                            Metrics =
                            [
                                new() { Metric = SensorMetric.Power, PreferredPlugins = ["generic-nvidia", "asus-astral"] },
                                new() { Metric = SensorMetric.Current, PreferredPlugins = ["generic-nvidia", "msi-psu"] },
                                new() { Metric = SensorMetric.Voltage, PreferredPlugins = ["asus-astral", "wireview-pro2"] }
                            ]
                        }
                    ]
                }
            }
        }));

        var window = new ShellWindow(shell) { Width = 1280, Height = 760, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            ClickShellAction(window, "Configuration");
            var navigation = window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MainNavigation");
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            foreach (var (tab, kind) in new[] { ("Nvidia", "GPU"), ("ROG Astral", "GPU"), ("MSI PSU", "PSU") })
            {
                SelectTab(tab);
                var section = window.GetVisualDescendants().OfType<SectionPanel>().First();
                var header = (StackPanel)section.HeaderActions!;
                var refresh = header.Children.OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == $"Refresh {kind} list");
                TestAssert.True(refresh is { Content: Image, IsEnabled: true }, "The plugin header should contain an icon-only refresh button.");
                var picker = header.Children.OfType<ComboBox>().Single();
                TestAssert.Equal($"Selected {kind}", AutomationProperties.GetName(picker));
                if (tab == "Nvidia")
                {
                    TestAssert.True(picker.ItemTemplate!.Build(null) is TextBlock { Text: null },
                        "A missing GPU selection must render without dereferencing the item.");
                    var nvidia = shell.Configuration.Plugins.Single(p => p.IsNvidia).Nvidia;
                    var additional = section.GetVisualDescendants().OfType<ItemsControl>()
                        .Single(control => ReferenceEquals(control.ItemsSource, nvidia.AdditionalGpus));
                    TestAssert.True(additional.ItemTemplate!.Build(null) is null, "Clearing an additional GPU must leave its row empty.");
                    shell.Configuration.SetNvidiaDevices([new("test-gpu", "GeForce RTX 5090", "/gpu-nvidia/0")]);
                    Dispatcher.UIThread.RunJobs();
                    TestAssert.Equal(0, picker.SelectedIndex);
                    picker.SelectedIndex = 1;
                    shell.Configuration.SetNvidiaDevices([]);
                    Dispatcher.UIThread.RunJobs();
                    TestAssert.Equal("test-gpu", shell.Configuration.Plugins.Single(p => p.IsNvidia).Nvidia.SelectedDevice.Id);
                    TestAssert.Equal(1, picker.SelectedIndex);
                    picker.SelectedIndex = 0;
                }
                var strip = tabs.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "TabStripFrame");
                AssertAlignedHorizontally(navigation, strip, window);
                AssertAlignedHorizontally(navigation, section, window);

                var enabled = header.Children.OfType<ToggleSwitch>().Single();
                enabled.IsChecked = false;
                TestAssert.True(!refresh.IsEnabled, "Refresh should be disabled when the plugin is disabled.");
                enabled.IsChecked = true;
                TestAssert.True(refresh.IsEnabled, "Refresh should be available when the plugin is enabled again.");
            }

            var msi = shell.Configuration.Plugins.Single(plugin => plugin.IsMsi).Msi;
            var mode = window.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Fan mode");
            mode.SelectedIndex = (int)MsiFanControl.Manual;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(window.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(number => AutomationProperties.GetName(number) == "Fan duty (%)").IsEffectivelyVisible,
                "Fixed duty should show the inline duty input.");
            mode.SelectedIndex = (int)MsiFanControl.Curve;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal((int)MsiFanControl.Curve, msi.FanModeIndex);
            TestAssert.True(window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Edit fan curve").IsEffectivelyVisible,
                "Curve mode should show the inline editor action.");
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "configuration-msi.png");

            SelectTab("WireView Pro II");
            var inputs = window.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            TestAssert.True(inputs.Any(number => number.Value == 1000),
                $"Selected tab: {(tabs.SelectedItem as TabItem)?.Header}, content: {tabs.SelectedContent?.GetType().Name}, "
                + $"numeric inputs: {string.Join(", ", inputs.Select(number => number.Value))}");
            var input = inputs.Single(number => number.Value == 1000);
            input.SetCurrentValue(NumericUpDown.ValueProperty, 1300m);
            Dispatcher.UIThread.RunJobs();

            TestAssert.Equal(1300d, shell.Configuration.Plugins.Single(plugin => plugin.IsWireView).PollIntervalMs);
            TestAssert.True(shell.Configuration.IsDirty, "The editor should register the Avalonia setting change.");
            var apply = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Apply");
            TestAssert.True(apply.IsEnabled, "Apply should be accessible from the heading while there is a draft.");
            TestAssert.Equal(Color.Parse("#111927"), ((ISolidColorBrush)apply.Background!).Color);
            TestAssert.Equal(Color.Parse("#39EED1"), ((ISolidColorBrush)apply.BorderBrush!).Color);
            TestAssert.Equal(Color.Parse("#39EED1"), ((ISolidColorBrush)apply.Foreground!).Color);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "configuration-wireview.png");

            SelectTab("Source selections");
            var lists = window.GetVisualDescendants().OfType<EditableList>().ToArray();
            TestAssert.Equal(3, lists.Length);
            TestAssert.True(window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "ROG Astral"),
                "Source priority rows should display the plugin label.");
            var profile = shell.Configuration.ConnectorProfiles.SelectedProfile!;
            var power = profile.Metrics.Single(metric => metric.Metric == SensorMetric.Power);
            var addSource = window.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == "Power source to add");
            TestAssert.True(addSource.SelectedItem is null, "Opening Source selections should show an unselected source dropdown.");
            TestAssert.True(addSource.ItemTemplate!.Build(null) is TextBlock { Text: null },
                "Rendering an empty source selection must preserve the placeholder.");
            TestAssert.Equal("Choose a source", addSource.PlaceholderText);

            addSource.SelectedItem = addSource.Items.OfType<ConnectorPluginChoice>()
                .Single(option => option.Label == "WireView Pro II");
            var add = window.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == "Add source");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal("WireView Pro II", power.SelectedSource?.Label);
            TestAssert.Equal(3, power.Sources.Count);
            TestAssert.True(addSource.SelectedItem is null && !addSource.IsEnabled && !add.IsEnabled,
                "Adding the last available source should leave the dropdown and add button disabled.");
            TestAssert.Equal("No additional sources", addSource.PlaceholderText);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "configuration-sources.png");

            void SelectTab(string label)
            {
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, label));
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            window.Close();
        }
    }

    public static void FanCurveKeepsActionsVisible(string? screenshotDirectory)
    {
        var snapshot = $$"""
            {"deviceId":"fixture","model":"MSI PSU","revision":"1","observedAt":"{{DateTimeOffset.UtcNow:O}}",
             "pinCurrentsA":[],"temperatureC":48,"fanRpm":350,"automaticFan":false,"fanDutyPercent":13,"targetFanDutyPercent":25,
             "fanControllerMessage":"Fan controller test warning."}
            """;
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(snapshot)) { BaseAddress = address });
        var frame = DashboardFixture(shell);
        shell.Dashboard.Apply(frame, shell.Preferences, frame.Timestamp);

        var editor = new MsiSettingsEditorViewModel(new MsiOptions
        {
            FanControl = MsiFanControl.Curve,
            FanCurve = new MsiFanCurve([new(30, 0), new(40, 25), new(50, 40), new(60, 50), new(70, 75), new(80, 100)])
        });
        var window = new FanCurveWindow(editor, shell) { RequestedThemeVariant = ThemeVariant.Dark };
        var defaultWidth = window.Width;
        var defaultHeight = window.Height;
        window.Width = 800;
        window.Height = 520;
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var requested = window.GetVisualDescendants().OfType<MetricDisplay>().Single(item => item.Label == "Requested fan duty");
            TestAssert.Equal("25 %", requested.Value);
            AssertReadoutRow();
            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer => viewer.Name == "CurvePointScroll");
            TestAssert.True(scroll.Extent.Height > scroll.Viewport.Height, "Only the point list should scroll at the minimum window height.");
            var done = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Done");
            var cancel = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Cancel");
            var restore = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Restore defaults");
            var curve = window.GetVisualDescendants().OfType<SimpleCurveControl>().Single();
            TestAssert.True(curve.Markers.Any(marker => !marker.Filled && marker.Position == new Point(48, 25)),
                "The requested fan duty should use a separate hollow marker.");
            TestAssert.True(window.GetVisualDescendants().OfType<ContentControl>()
                .Any(item => item is { IsVisible: true, Content: "Fan controller test warning." }),
                "The backend fan controller warning should be shown.");
            var restorePosition = restore.TranslatePoint(default, window)!.Value;
            foreach (var action in new[] { restore, cancel, done })
            {
                var position = action.TranslatePoint(default, window)!.Value;
                TestAssert.Equal(restorePosition.Y, position.Y);
                TestAssert.True(position.Y + action.Bounds.Height <= window.ClientSize.Height,
                    "Actions should stay visible while the point table scrolls.");
                TestAssert.True(position.X >= 0 && position.X + action.Bounds.Width <= window.ClientSize.Width,
                    "The action row should fit at the minimum window width.");
            }

            var add = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Add point");
            TestAssert.True(!add.IsEnabled, "The editor should cap the curve at six points.");
            var pointInputs = scroll.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            TestAssert.Equal(12, pointInputs.Length);
            TestAssert.True(pointInputs.All(input => input.ShowButtonSpinner), "Curve points should use visible steppers.");
            var temperature = pointInputs.First();
            var text = temperature.GetVisualDescendants().OfType<TextBox>().Single();
            TestAssert.Equal(TextAlignment.Center, text.TextAlignment);
            TestAssert.Equal(Avalonia.Layout.VerticalAlignment.Center, text.VerticalContentAlignment);
            text.Focus();
            window.KeyTextInput("abc");
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal("30", text.Text);
            TestAssert.Equal(30d, editor.CurvePoints[0].TemperatureC);

            var duty = pointInputs[1];
            var up = duty.GetVisualDescendants().OfType<RepeatButton>().Single(button => button.Name == "PART_IncreaseButton");
            var location = up.TranslatePoint(new Point(up.Bounds.Width / 2, up.Bounds.Height / 2), window)!.Value;
            window.MouseDown(location, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(location, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(25m, duty.Value!.Value);
            TestAssert.Equal(0d, editor.CurvePoints[0].DutyPercent);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "fan-curve-compact.png");

            window.Width = defaultWidth;
            window.Height = defaultHeight;
            Dispatcher.UIThread.RunJobs();

            AssertReadoutRow();
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "fan-curve.png");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.True(!window.IsVisible, "Cancel should close the curve editor.");
            TestAssert.Equal(0d, editor.CurvePoints[0].DutyPercent);
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }

        var applyWindow = new FanCurveWindow(editor, shell);
        applyWindow.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var firstDuty = applyWindow.GetVisualDescendants().OfType<NumericUpDown>()
                .First(input => AutomationProperties.GetName(input) == "Duty (%)");
            firstDuty.SetCurrentValue(NumericUpDown.ValueProperty, 35m);
            var done = applyWindow.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Done");
            done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.True(!applyWindow.IsVisible, "Done should close the curve editor after validating the draft.");
            TestAssert.Equal(35d, editor.CurvePoints[0].DutyPercent);
        }
        finally
        {
            if (applyWindow.IsVisible)
            {
                applyWindow.Close();
            }
        }

        return;

        void AssertReadoutRow()
        {
            var readouts = window.GetVisualDescendants().OfType<MetricDisplay>().ToArray();
            TestAssert.Equal(3, readouts.Length);
            var firstReadoutY = readouts[0].TranslatePoint(default, window)!.Value.Y;
            var rightEdge = 0d;

            foreach (var readout in readouts)
            {
                var position = readout.TranslatePoint(default, window)!.Value;
                TestAssert.Equal(firstReadoutY, position.Y);
                TestAssert.True(position.X >= rightEdge, "Readout cards should appear next to each other.");
                rightEdge = position.X + readout.Bounds.Width;

                var label = readout.GetVisualDescendants().OfType<TextBlock>().Single(item => item.Text == readout.Label);
                var singleLine = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize };
                singleLine.Measure(Size.Infinity);
                TestAssert.True(label.Bounds.Height <= singleLine.DesiredSize.Height + 1, $"'{label.Text}' should fit on one line.");
            }

            TestAssert.True(rightEdge <= window.ClientSize.Width, "The readout row should fit inside the window.");
        }
    }

    public static void FanCurveRestoreStagesAutomaticMode()
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler("{}")) { BaseAddress = address });
        var editor = new MsiSettingsEditorViewModel(new MsiOptions { FanControl = MsiFanControl.Curve });
        var window = new FanCurveWindow(editor, shell);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var restore = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Restore defaults");
            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal((int)MsiFanControl.Automatic, editor.FanModeIndex);
            TestAssert.True(!window.IsVisible, "Restore defaults should return to the main configuration.");
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    public static void SecondInstanceQueuesActivationDuringStartup()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var first = new SingleInstance(diagnostic: true);
        using var second = new SingleInstance(diagnostic: true);
        TestAssert.True(first.IsFirst && !second.IsFirst, "Only the first process may open the main window.");

        using var activationManualResetEventSlim = new ManualResetEventSlim();
        using var warningManualResetEventSlim = new ManualResetEventSlim();
        second.RequestWarnings(SingleInstance.WarningDevice(["--warnings", "COM12"]));
        first.ListenForWarnings(id =>
        {
            if (id == "com12")
            {
                warningManualResetEventSlim.Set();
            }
        });
        TestAssert.True(warningManualResetEventSlim.Wait(TimeSpan.FromSeconds(3)), "The running desktop should receive the notifier's selected port.");
        second.RequestActivation();
        first.ListenForActivation(activationManualResetEventSlim.Set);
        TestAssert.True(activationManualResetEventSlim.Wait(TimeSpan.FromSeconds(3)), "Activation should survive until the main window is ready.");
    }

    public static void SafeguardReportDisplaysPinCharts()
    {
        var time = DateTimeOffset.UtcNow;
        var telemetry = new SafeguardTelemetry(time,
        [
            new(new("wireview-pro2", "fixture", SensorComponent.GpuPin, SensorMetric.Current, 1), SensorUnits.For(SensorMetric.Current), 7.5, time),
            new(new("wireview-pro2", "fixture", SensorComponent.GpuPin, SensorMetric.Power, 1), SensorUnits.For(SensorMetric.Power), 90, time),
            new(new("wireview-pro2", "fixture", SensorComponent.GpuPin, SensorMetric.Voltage, 1), SensorUnits.For(SensorMetric.Voltage), 12.0, time)
        ]);
        var report = new SafeguardReport(Guid.NewGuid(), SafeguardScripts.Simulation, time, 2, 5000, "Complete", telemetry);
        var window = new SafeguardExecutionReportWindow(report);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var titles = window.GetVisualDescendants().OfType<SectionPanel>().Select(panel => panel.Header?.ToString()).ToArray();
            foreach (var metric in new[] { "Current", "Power", "Voltage" })
            {
                TestAssert.True(titles.Contains($"WireView Pro II · Pins · {metric}"), $"The report should show a separate {metric} chart.");
            }

            var pins = window.GetVisualDescendants().OfType<PinBar>().ToArray();
            TestAssert.Equal(3, pins.Length);
            TestAssert.True(pins.All(pin => pin is { Label: "P1", FillFraction: > 0 }), "The charts should show the recorded pin values.");
        }
        finally
        {
            window.Close();
        }
    }

    public static void EventLogRecoversAfterAnInvalidStreamPage()
    {
        var historyReads = 0;
        using var http = new HttpClient(new JsonResponseHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/stream"))
            {
                return historyReads == 1 ? "data: {}\n\n" : "";
            }
            var sequence = ++historyReads;
            var page = new ServiceLogPage("fixture", 1, sequence,
                [new(sequence, DateTimeOffset.UtcNow, ServiceLogLevel.Information, "test", "fixture", "event", null)]);
            return System.Text.Json.JsonSerializer.Serialize(page, ClientJsonContext.Default.ServiceLogPage);
        })) { BaseAddress = new Uri("http://localhost/") };
        using var stop = new CancellationTokenSource();
        var window = new Window { Content = new EventLogPage(new ServiceLogClient(http), stop.Token) };
        window.Show();
        try
        {
            bool Shows(string message) => window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == message);
            AvaloniaControlsTests.PumpUntil(() => Shows("The backend returned an incomplete event log page."));
            AvaloniaControlsTests.PumpUntil(() => historyReads >= 2 && Shows("Following backend events"));
        }
        finally
        {
            stop.Cancel();
            window.Close();
        }
    }

    public static void MatchesEventTableAndDialogLayouts(string? screenshotDirectory)
    {
        var now = DateTimeOffset.Now;
        var history = new ServiceLogPage("headless", 1, 3,
        [
            new(1, now.AddSeconds(-25), ServiceLogLevel.Information, "started", "Service", "Sensor stream started.", null),
            new(2, now.AddSeconds(-12), ServiceLogLevel.Warning, "stale", "ROG Astral", "GPU pin readings are stale.", null),
            new(3, now, ServiceLogLevel.Error, "poll", "MSI PSU", "The PSU did not respond to the telemetry request.", null)
        ]);
        var json = System.Text.Json.JsonSerializer.Serialize(history, ClientJsonContext.Default.ServiceLogPage);
        using var http = new HttpClient(new JsonResponseHandler(json)) { BaseAddress = new Uri("http://localhost/") };
        using var stop = new CancellationTokenSource();
        var window = new Window
        {
            Width = 1440,
            Height = 680,
            RequestedThemeVariant = ThemeVariant.Dark,
            Content = new EventLogPage(new ServiceLogClient(http), stop.Token)
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var list = window.GetVisualDescendants().OfType<ListBox>().Single();
            TestAssert.Equal(3, list.ItemCount);
            TestAssert.Equal(3L, ((ServiceLogEntry)list.Items[0]!).Sequence);
            list.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var selected = window.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsSelected);
            var surface = selected.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "RowSurface");
            TestAssert.Equal(Color.Parse("#1B273C"), ((ISolidColorBrush)surface.Background!).Color);
            TestAssert.Equal(4, window.GetVisualDescendants().OfType<ColumnHeader>().Count());
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "event-log.png");
        }
        finally
        {
            window.Close();
            stop.Cancel();
        }

        CheckDialog(PerformancePage.CreateControlsGuide(), "chart-controls-guide.png");
        CheckDialog(new ReleaseNotesWindow(new ReleaseNotes
        {
            ReleaseTag = "v1.0.9",
            PublishedAt = now,
            ReleaseUrl = "https://github.com/Codeh4ck/RTXLens/releases/tag/v1.0.9",
            Changelog = "1. **NVIDIA diagnostics.** Report active GPU boost limits and PCIe link status.\n"
                + "2. **Desktop GPU Status.** Show power and PCIe details alongside clocks, memory usage, temperatures, and fans."
        }), "release-notes.png");
        return;

        void CheckDialog(Window dialog, string fileName)
        {
            dialog.RequestedThemeVariant = ThemeVariant.Dark;
            dialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                TestAssert.Equal(WindowStartupLocation.CenterScreen, dialog.WindowStartupLocation);
                TestAssert.Equal(WindowDecorations.None, dialog.WindowDecorations);
                TestAssert.True(dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.Name == "CaptionTitle" && text.Text == dialog.Title), "The dialog should use the app's caption.");
                TestAssert.True(!dialog.CanResize && dialog.SizeToContent.HasFlag(SizeToContent.Height),
                    "The dialog should fit its content.");
                TestAssert.True(!dialog.GetVisualDescendants().OfType<ScrollViewer>().Any(),
                    "The dialog should display all content at once.");
                AvaloniaControlsTests.Capture(dialog, screenshotDirectory, fileName);
            }
            finally
            {
                dialog.Close();
            }
        }
    }

    public static void MatchesDashboardLayoutAtWideAndCompactWidths(string? screenshotDirectory)
    {
        using var shell = CreateShell();
        shell.SetPreferences(shell.Preferences with
        {
            RememberWindowSize = false,
            RememberWindowPosition = false,
            Theme = AppTheme.Dark,
            StartupTabId = "asus-astral",
            ShowAsusPsuCurrent = true,
            AsusPsuConnector = 2
        });

        var frame = DashboardFixture(shell);
        shell.Dashboard.Apply(frame, shell.Preferences, frame.Timestamp);
        shell.Dashboard.Connection = "Service connected";

        var window = new ShellWindow(shell) { Width = 1520, Height = 890, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var tabs = window.GetVisualDescendants().OfType<RadioButton>().Where(button => button.GroupName == "MainTabs" && button.IsVisible);
            TestAssert.True(tabs.Select(button => button.Content as string).SequenceEqual(
                ["WireView Pro II", "ROG Astral", "MSI PSU", "GPU Status", "Warnings", "Performance Chart", "Event Log"]),
                "Main tabs should follow the hardware and tools order.");

            var maximize = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "MaximizeButton");
            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(WindowState.Maximized, window.WindowState);
            TestAssert.Equal("Restore", AutomationProperties.GetName(maximize));
            maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(WindowState.Normal, window.WindowState);
            Dispatcher.UIThread.RunJobs();

            var fpsBadge = window.FindControl<Border>("ForegroundFrameRateBadge")!;
            TestAssert.True(fpsBadge.IsVisible, "The FPS badge is visible by default.");
            shell.SetPreferences(shell.Preferences with { ShowFpsCounter = false });
            Dispatcher.UIThread.RunJobs();
            TestAssert.False(fpsBadge.IsVisible, "Applying the FPS preference should hide the badge.");
            shell.SetPreferences(shell.Preferences with { ShowFpsCounter = true });
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(fpsBadge.IsVisible, "The badge should reappear when FPS is re-enabled.");

            var astralCards = Sections();
            var pins = astralCards.Single(panel => Equals(panel.Header, "Pin distribution"));
            var status = astralCards.Single(panel => Equals(panel.Header, "GPU status"));
            TestAssert.Equal(0, Grid.GetColumn(pins));
            TestAssert.Equal(1, Grid.GetColumn(status));

            var vram = window.GetVisualDescendants().OfType<ReadingText>().Single(text => text.Reading?.Contains(" / ") == true);
            TestAssert.True(vram.GetVisualAncestors().OfType<Viewbox>().Any(), "VRAM usage should stay on a single line.");
            TestAssert.True(vram.Inlines!.Count > 1, "Units should have separate muted inlines.");
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "dashboard-astral.png");

            Navigate("WireView Pro II");
            var fault = window.GetVisualDescendants().OfType<MetricDisplay>().Single(metric => metric.Label == "Fault Status");
            TestAssert.Equal(4, Grid.GetColumn(fault));
            TestAssert.True(fault.Classes.Contains("error"), "Active faults should use the error palette.");
            TestAssert.Equal(Colors.White, ((ISolidColorBrush)fault.Foreground!).Color);
            var icon = fault.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MetricIcon");
            TestAssert.Equal(Color.Parse("#FF819A"), ((ISolidColorBrush)icon.Background!).Color);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "dashboard-wireview-faults.png");

            window.Width = 900;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(1, Grid.GetRow(fault));
            TestAssert.Equal(1, Grid.GetColumn(fault));
            TestAssert.Equal(1, Grid.GetRow(Sections().Single(panel => Equals(panel.Header, "GPU status"))));
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "dashboard-wireview-compact.png");

            window.Width = 1520;
            Navigate("GPU Status");
            TestAssert.Equal(1, Grid.GetColumn(Sections().Single(panel => Equals(panel.Header, "GPU Power Status"))));
            TestAssert.Equal(2, Grid.GetColumn(Sections().Single(panel => Equals(panel.Header, "GPU PCIe Status"))));
            var scale = window.GetVisualDescendants().OfType<RangeMarkerTrack>().Single();
            TestAssert.Equal(0.75, scale.ActivePosition!.Value);
            TestAssert.Equal(1d, scale.ReferencePosition!.Value);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "dashboard-nvidia.png");
            var details = window.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Show boost limit details");
            var flyout = (Flyout)details.Flyout!;
            flyout.ShowAt(details);
            Dispatcher.UIThread.RunJobs();
            var presenter = ((Control)flyout.Content!).GetVisualAncestors().OfType<FlyoutPresenter>().Single();
            TestAssert.Equal(Colors.Transparent, ((ISolidColorBrush)presenter.Background!).Color);
            TestAssert.Equal(new Thickness(0), presenter.Padding);
            flyout.Hide();

            Navigate("MSI PSU");
            TestAssert.Equal(12, window.GetVisualDescendants().OfType<PinTrack>().Count());
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "dashboard-msi.png");

            LoadRecording(shell.Recorder, frame);
            Navigate("Performance Chart");
            var charts = window.GetVisualDescendants().OfType<XyLineChart>().ToArray();
            TestAssert.Equal(4, charts.Length);
            var categories = window.GetVisualDescendants().OfType<Expander>().Select(panel => panel.Tag).ToArray();
            var gpuMetrics = Array.IndexOf(categories, "GPU metrics");
            TestAssert.True(gpuMetrics >= 0 && Equals(categories.ElementAtOrDefault(gpuMetrics + 1), "Frame rate"),
                "Frame rate should appear immediately below GPU metrics.");
            var fpsChart = Sections().Single(panel => Equals(panel.Header, "Frame rate"))
                .GetVisualDescendants().OfType<XyLineChart>().Single();
            TestAssert.Equal("144 FPS", fpsChart.YAxis.Formatter!(144));
            TestAssert.True(charts.All(chart => chart.ShowLegendValues), "Every performance chart should show legend values.");
            TestAssert.False(window.GetVisualDescendants().OfType<ToggleSwitch>()
                .Any(toggle => Equals(toggle.OffContent, "Include values in legend")), "Legend values should not require a toggle.");
            var expander = window.GetVisualDescendants().OfType<Expander>().First(panel => panel is { Tag: string, IsEffectivelyVisible: true });
            var header = expander.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "ExpanderHeader");
            var target = header.TranslatePoint(new Point(20, 15), window)!.Value;
            window.MouseMove(target, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            var background = header.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ToggleButtonBackground");
            TestAssert.Equal(Color.Parse("#1B273C"), ((ISolidColorBrush)background.Background!).Color);
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "performance-chart.png");

            ClickShellAction(window, "Settings");
            var navigation = window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MainNavigation");
            var appearance = Sections().Single(panel => Equals(panel.Header, "Appearance"));
            var sidebar = window.GetVisualDescendants().OfType<TabControl>().Single();
            TestAssert.Equal(navigation.TranslatePoint(default, window)!.Value.X, sidebar.TranslatePoint(default, window)!.Value.X);
            TestAssert.Equal(RightEdge(navigation, window), RightEdge(appearance, window));
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "settings-aligned.png");
        }
        finally
        {
            window.Close();
        }

        return;

        SectionPanel[] Sections() => [.. window.GetVisualDescendants().OfType<SectionPanel>()];

        void Navigate(string label)
        {
            var tab = window.GetVisualDescendants().OfType<RadioButton>().Single(button => Equals(button.Content, label));
            tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void ClickShellAction(Window window, string label)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetName(item) == label);
        AvaloniaControlsTests.InvokeButton(button);
    }

    private static void AssertAlignedHorizontally(Control reference, Control actual, Window window)
    {
        TestAssert.Equal(reference.TranslatePoint(default, window)!.Value.X, actual.TranslatePoint(default, window)!.Value.X);
        TestAssert.Equal(RightEdge(reference, window), RightEdge(actual, window));
    }

    private static double RightEdge(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;

    private static void LoadRecording(PerformanceRecorder recorder, SensorSnapshot frame)
    {
        var readings = frame.Sensors.Where(reading => reading.Identity.PluginId is "asus-astral" or "wireview-pro2"
            && (reading.Identity.Component == SensorComponent.GpuPin
                || reading.Identity is { Component: SensorComponent.GpuConnector, Metric: SensorMetric.Power }));
        var series = readings
            .Concat(frame.Sensors.Where(reading => reading.Identity is
                { PluginId: "generic-nvidia", Component: SensorComponent.GpuCore, Metric: SensorMetric.Voltage }).Take(1))
            .Select((reading, index) =>
            {
                var source = reading.Identity.PluginId switch
                {
                    "asus-astral" => "ROG Astral",
                    "wireview-pro2" => "WireView Pro II",
                    _ => "NVIDIA"
                };
                var trace = PerformanceTrace.Create(reading, source, index)!;
                var samples = Enumerable.Range(0, 61).Select(second =>
                {
                    var load = Math.Clamp((second - 10) / 6d, 0, 1) * Math.Clamp((53 - second) / 6d, 0, 1);
                    var (baseReading, peak) = trace.Unit switch
                    {
                        "A" => (0.8, 7.6 + (index * 0.08)),
                        "mV" => (765, 1000),
                        _ => (45, 510 + (index * 15))
                    };
                    var value = baseReading + (load * (peak - baseReading + (Math.Sin((second * 0.6) + index) * peak * 0.012)));
                    return new PerformanceSample(second, value);
                }).ToArray();

                return new PerformanceSeries(trace, true, true, 0, samples.Length, samples);
            }).ToList();

        recorder.AcceptForegroundFrameRate(null, available: true);
        var fpsTrace = recorder.ReadFrame(null, new Dictionary<string, int>()).Series
            .Single(item => item.Trace.PlotGroup == PerformanceTrace.FrameRateCategory).Trace;
        PerformanceSample[] fpsSamples = [new(12, 144), new(27, 128), new(50, 142)];
        series.Add(new PerformanceSeries(fpsTrace, true, true, 0, fpsSamples.Length, fpsSamples));

        recorder.Import(new PerformanceChartFrame("fixture", frame.Timestamp, 60, false,
            series.Sum(item => item.Count), "Recording complete.", [.. series]));
    }

    private static SensorSnapshot DashboardFixture(ShellViewModel shell)
    {
        const string astral = "asus-astral";
        const string wireView = "wireview-pro2";
        const string nvidia = "generic-nvidia";
        const string msi = "msi-psu";
        var now = DateTimeOffset.UtcNow;
        var devices = new Dictionary<string, string>
        {
            [astral] = "nvidia-pci/01/00/2b8510de/89e31043",
            [wireView] = "wireview-pro-ii",
            [nvidia] = "NVIDIA GeForce RTX 5090",
            [msi] = "MSI MPG Ai1300TS"
        };
        shell.Dashboard.SetCatalog(new PluginCatalog(1,
        [
            .. devices.Select(pair => new PluginInfo(pair.Key, pair.Value, true, PluginState.Ready, now, null,
                pair.Key == wireView ? [PluginCapability.Restart, PluginCapability.FaultClear] : [PluginCapability.Restart]))
        ]));

        var readings = new List<SensorReading>();

        foreach (var plugin in new[] { astral, wireView, nvidia })
        {
            var loaded = plugin == wireView;
            Add(plugin, SensorComponent.GpuConnector, SensorMetric.Power, loaded ? 432 : 48.4, 1);
            Add(plugin, SensorComponent.GpuConnector, SensorMetric.Current, loaded ? 36 : 4.02, 1);
            Add(plugin, SensorComponent.GpuConnector, SensorMetric.Voltage, 12.04, 1);
        }

        for (var pin = 1; pin <= 6; pin++)
        {
            Add(astral, SensorComponent.GpuPin, SensorMetric.Current, 0.65 + (pin * 0.01), pin);
            Add(wireView, SensorComponent.GpuPin, SensorMetric.Current, 6, pin);
            Add(msi, SensorComponent.PsuPin, SensorMetric.Current, 0, pin, "1");
            Add(msi, SensorComponent.PsuPin, SensorMetric.Current, 0.56 + (pin * 0.01), pin, "2");
        }

        Add(wireView, SensorComponent.GpuConnector, SensorMetric.PowerCapability, 600, 1);
        Add(wireView, SensorComponent.MonitorBoard, SensorMetric.FaultStatus, 0x04);
        Add(wireView, SensorComponent.MonitorBoard, SensorMetric.FaultLog, 0x14);
        Add(wireView, SensorComponent.MonitorBoard, SensorMetric.Temperature, 40, 1);
        Add(wireView, SensorComponent.MonitorBoard, SensorMetric.Temperature, 42, 2);
        Add(wireView, SensorComponent.ExternalProbe, SensorMetric.Temperature, 35, 1);
        Add(wireView, SensorComponent.ExternalProbe, SensorMetric.Temperature, 36, 2);

        Add(nvidia, SensorComponent.GpuCore, SensorMetric.Utilization, 9);
        Add(nvidia, SensorComponent.GpuCore, SensorMetric.Voltage, 0.835);
        Add(nvidia, SensorComponent.GpuCore, SensorMetric.Clock, 1305);
        Add(nvidia, SensorComponent.GpuMemory, SensorMetric.Clock, 405);
        Add(nvidia, SensorComponent.GpuMemory, SensorMetric.MemoryUsed, 4282);
        Add(nvidia, SensorComponent.GpuMemory, SensorMetric.MemoryTotal, 32607);
        Add(nvidia, SensorComponent.GpuCore, SensorMetric.Temperature, 33.7);
        Add(nvidia, SensorComponent.GpuMemory, SensorMetric.Temperature, 44);
        for (var fan = 1; fan <= 2; fan++)
        {
            Add(nvidia, SensorComponent.GpuFan, SensorMetric.FanSpeed, 0, fan);
            Add(nvidia, SensorComponent.GpuFan, SensorMetric.FanDuty, 0, fan);
        }

        Add(nvidia, SensorComponent.GpuPowerLimits, SensorMetric.MinimumPowerLimit, 400);
        Add(nvidia, SensorComponent.GpuPowerLimits, SensorMetric.MaximumPowerLimit, 600);
        Add(nvidia, SensorComponent.GpuPowerLimits, SensorMetric.EnforcedPowerLimit, 550);
        Add(nvidia, SensorComponent.GpuPowerLimits, SensorMetric.DefaultPowerLimit, 600);
        Add(nvidia, SensorComponent.GpuPerformance, SensorMetric.ActiveClockReasons, 1);
        Add(nvidia, SensorComponent.GpuPerformance, SensorMetric.PerformanceState, 5);
        Add(nvidia, SensorComponent.GpuPerformance, SensorMetric.SupportedPerformanceStates, 299);

        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.LinkGeneration, 5);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.LinkWidth, 8);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.MaximumSystemLinkGeneration, 5);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.MaximumLinkWidth, 16);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.MaximumGpuLinkGeneration, 5);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.ReceiveThroughput, 10240);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.TransmitThroughput, 2048);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.ReplayCount, 0);
        Add(nvidia, SensorComponent.GpuPcie, SensorMetric.ReplayRolloverCount, 0);

        Add(msi, SensorComponent.Psu, SensorMetric.Temperature, 47);
        Add(msi, SensorComponent.Psu, SensorMetric.FanSpeed, 0);
        Add(msi, SensorComponent.Psu, SensorMetric.FanDuty, 0);
        Add(msi, SensorComponent.Psu, SensorMetric.FanAutomatic, 1);

        return new SensorSnapshot(1, 1, now, [.. readings],
            [.. devices.Select(pair => new PluginHealth(pair.Key, PluginState.Ready, now, pair.Value))], [])
        {
            PinWarningLimits = [new(astral, devices[astral], 9.5), new(wireView, devices[wireView], 9.2)]
        };

        void Add(string plugin, SensorComponent component, SensorMetric metric, double value,
            int? channel = null, string? connector = null) =>
            readings.Add(new SensorReading(new SensorIdentity(plugin, devices[plugin], component, metric, channel, connector),
                SensorUnits.For(metric), value, now));
    }

    private static ShellViewModel CreateShell(Func<Uri, HttpClient>? transport = null)
    {
        var storage = Path.Combine(Path.GetTempPath(), $"rtxlens-{Guid.NewGuid():N}");
        var appearance = new AppearanceViewModel(Application.Current!, new AppearanceStore(Path.Combine(storage, "appearance.json")));
        return new ShellViewModel(new PreferencesStore(Path.Combine(storage, "preferences.json")), appearance, transport);
    }

    public static void SafeguardScriptDialogsFitTheirParameters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (var script in SafeguardScripts.All)
        {
            var window = new SafeguardScriptWindow(script, null, Path.GetTempPath(), 2);
            window.Show();

            try
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                TestAssert.False(window.CanResize || window.CanMaximize, "The script dialog should have a fixed size.");
                TestAssert.Equal(SizeToContent.Height, window.SizeToContent);
                var controls = window.Body!.GetVisualDescendants().OfType<Control>().ToArray();

                foreach (var parameter in script.Parameters.Values)
                {
                    VerifyVisible(parameter.Label);
                }

                VerifyVisible("Cancel");
                VerifyVisible("Save parameters");
                if (script.SendsMail)
                {
                    VerifyVisible("Send test email");
                    var testEmail = controls.OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Send test email");
                    var icon = testEmail.GetVisualDescendants().OfType<Image>().Single();
                    TestAssert.True(ReferenceEquals(DesktopControls.Icon("mail-action"), icon.Source),
                        "The test email button should use the envelope icon.");
                }

                void VerifyVisible(string name)
                {
                    var control = controls.Single(item => AutomationProperties.GetName(item) == name);
                    var bounds = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window);
                    TestAssert.True(control.Bounds is { Width: > 0, Height: > 0 } && bounds is { } corner
                        && corner.X <= window.ClientSize.Width && corner.Y <= window.ClientSize.Height,
                        $"{name} should fit inside the script dialog.");
                    TestAssert.True(control.FindAncestorOfType<ScrollViewer>() is null, $"{name} should be visible without scrolling.");
                }
            }
            finally
            {
                window.Close();
            }
        }
    }

    public static void SafeguardLoadsAndReloadsConnectors(string? screenshotDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var shell = CreateShell();
        var installation = Path.Combine(Path.GetTempPath(), "afterburner-layout-fixture");
        var plugin = """
            [Settings]
            GPUSafeguard=1
            SoftwareAlarm=1
            MaxCurrent=9.2
            CurrentDif=1.2
            """u8.ToArray();
        var profile = """
            [Settings]
            Sources=+PSU 12VHPWR1 alarm,+PSU 12VHPWR2 alarm
            [Monitoring]
            PSU.dll=1
            [Source PSU 12VHPWR1 alarm]
            AlarmTimeout=2000
            [Source PSU 12VHPWR2 alarm]
            AlarmTimeout=3000
            """u8.ToArray();
        var baseline = new AfterburnerChangeSet(installation,
        [
            new("Plugins/Monitoring/PSU.cfg", plugin, plugin),
            new("Profiles/MSIAfterburner.cfg", profile, profile)
        ]);
        var window = new AfterburnerSettingsWindow(shell, () => []);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.PresentConfiguration(baseline);
            Dispatcher.UIThread.RunJobs();
            var badges = window.GetVisualDescendants().OfType<ContentControl>().Where(control => control.Classes.Contains("badge")).ToArray();
            window.PresentInstallationStatus(new AfterburnerInstallation(installation, "4.6.7.16935", true, true));
            VerifyBadge("Afterburner 4.6.7.16935", "success");
            VerifyBadge("PSU.dll present", "success");

            window.PresentInstallationStatus(new AfterburnerInstallation(installation, "4.6.6", true, true));
            VerifyBadge("Afterburner 4.6.6", "error");
            VerifyBadge("PSU.dll present", "success");

            window.PresentInstallationStatus(new AfterburnerInstallation(installation, "4.6.7.16935", false, true));
            VerifyBadge("Afterburner 4.6.7.16935", "success");
            VerifyBadge("PSU.dll unavailable", "error");

            window.PresentInstallationStatus(null);
            VerifyBadge("Afterburner version unavailable", "error");
            VerifyBadge("PSU.dll unavailable", "error");

            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single(tab => tab.Name == "SafeguardConnectorTabs");
            TestAssert.Equal(2000, VisibleTimeout());
            var hiddenConnector = (AfterburnerConnectorEditor)((TabItem)tabs.Items[1]!).Content!;
            TestAssert.Equal(3000, hiddenConnector.Read().AlarmTimeoutMs);
            TestAssert.False(window.HasChanges, "A freshly loaded configuration should have no pending changes.");
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(3000, VisibleTimeout());
            TestAssert.False(window.HasChanges, "Switching connectors should not create pending changes.");

            var timeout = hiddenConnector.GetVisualDescendants().OfType<ValidatedNumberInput>().Single();
            timeout.Text = "";
            TestAssert.True(window.HasChanges, "Clearing a saved timeout should count as an edit.");
            timeout.Value = 3500;
            TestAssert.True(window.HasChanges, "Changing a timeout should count as an edit.");
            timeout.Value = 3000;
            TestAssert.False(window.HasChanges, "Restoring the saved timeout should clear pending changes.");

            window.PresentConfiguration(baseline, tabs.SelectedIndex);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(3000, VisibleTimeout());

            var backups = Enumerable.Range(0, 14)
                .Select(index => new AfterburnerBackup(index.ToString(), DateTimeOffset.UtcNow.AddMinutes(-index),
                    index == 0 ? "Saved working configuration" : "Before apply", installation, []))
                .ToArray();
            window.PresentBackups(backups);
            Dispatcher.UIThread.RunJobs();
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "SafeguardBackups");
            var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
            var date = buttons.Single(button => AutomationProperties.GetName(button) == "Sort by date and time");
            var name = buttons.Single(button => AutomationProperties.GetName(button) == "Sort by name");
            var backupHeader = date.FindAncestorOfType<Border>()!;
            HoverHeader(2, date);
            HoverHeader(backupHeader.Bounds.Width - 2, name);
            window.MouseMove(new Point(0, 0), RawInputModifiers.None);

            TestAssert.Equal("0", FirstBackup());
            list.SelectedItems!.Add(backups[0]);
            list.SelectedItems.Add(backups[1]);
            date.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal("13", FirstBackup());
            name.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal("1", FirstBackup());
            name.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal("0", FirstBackup());
            TestAssert.Equal(2, list.SelectedItems.Count);

            var restart = buttons.Single(button => AutomationProperties.GetName(button) == "Start Afterburner");
            var apply = buttons.Single(button => AutomationProperties.GetName(button) == "Apply Afterburner settings");
            TestAssert.True(restart.TranslatePoint(default, window)!.Value.X < apply.TranslatePoint(default, window)!.Value.X,
                "Restart should be on the left of Apply.");
            TestAssert.Equal(SizeToContent.Manual, window.SizeToContent);
            TestAssert.Equal(1120d, window.Bounds.Width);

            Dispatcher.UIThread.RunJobs();
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            TestAssert.True(scroll.Extent.Height > scroll.Viewport.Height, "The backup table should scroll within its panel.");
            list.ScrollIntoView(list.ItemCount - 1);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(scroll.Offset.Y > 0, "The last backup should be reachable by scrolling.");
            list.ScrollIntoView(0);
            Dispatcher.UIThread.RunJobs();
            var outerScroll = (ScrollViewer)window.Body!;
            TestAssert.True(outerScroll.Extent.Height <= outerScroll.Viewport.Height + 1,
                "The default Safeguard+ window should fit the configuration and connector controls.");
            AvaloniaControlsTests.Capture(window, screenshotDirectory, "safeguard-settings.png");

            var connectorEditor = (AfterburnerConnectorEditor)((TabItem)tabs.Items[1]!).Content!;
            var alarmAction = connectorEditor.GetVisualDescendants().OfType<ComboBox>()
                .Single(selector => selector.Items.Contains("Run bundled script"));
            try
            {
                tabs.SelectedIndex = 0;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var shortHeight = window.ClientSize.Height;

                alarmAction.SelectedIndex = 2;
                tabs.SelectedIndex = 1;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                TestAssert.True(window.ClientSize.Height > shortHeight, "The bundled-script controls should increase the window height.");
                TestAssert.True(outerScroll.Extent.Height <= outerScroll.Viewport.Height + 1,
                    "The selected connector's bundled-script controls should fit without scrolling.");
                TestAssert.Equal(1120d, window.Bounds.Width);
            }
            finally
            {
                alarmAction.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
            }


            window.Close();
            TestAssert.False(window.IsVisible, "Closing an untouched configuration should not open a discard dialog.");

            void HoverHeader(double x, Button button)
            {
                var point = backupHeader.TranslatePoint(new Point(x, backupHeader.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                TestAssert.True(button.IsPointerOver, "The sortable header should respond to hover at the table edge.");
            }

            void VerifyBadge(string text, string tone)
            {
                var badge = badges.Single(control => Equals(control.Content, text));
                TestAssert.True(badge.Classes.Contains(tone), $"{text} should use the {tone} badge colors.");
            }

            string FirstBackup() => list.Items.Cast<AfterburnerBackup>().First().Id;
            int? VisibleTimeout() => tabs.GetVisualDescendants().OfType<AfterburnerConnectorEditor>().Single().Read().AlarmTimeoutMs;
        }
        finally
        {
            window.Close();
        }
    }

#if TELEMETRY_DEBUG
#if !DEBUG
    public static void ReleaseDebugConsoleRequiresShortcut()
    {
        using var shell = CreateShell();
        var window = new ShellWindow(shell);
        window.Show();

        try
        {
            ClickShellAction(window, "Configuration");
            var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Maintenance"));
            Dispatcher.UIThread.RunJobs();

            var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
            var console = buttons.Single(button => AutomationProperties.GetName(button) == "Open Debug Console");
            var restart = buttons.Single(button => AutomationProperties.GetName(button) == "Restart backend service");
            TestAssert.False(console.IsVisible, "The console should start hidden in Release.");

            const KeyModifiers modifiers = KeyModifiers.Control | KeyModifiers.Alt;
            PressF11(modifiers);
            TestAssert.False(console.IsVisible, "The shortcut should require all three modifiers.");

            PressF11(modifiers | KeyModifiers.Shift);
            TestAssert.True(console.IsEffectivelyVisible, "The shortcut should reveal the Maintenance button.");
            TestAssert.False(shell.IsSimulation, "Revealing the button should leave live monitoring active.");
            TestAssert.Equal(0, window.OwnedWindows.Count);

            console.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var debugWindow = window.OwnedWindows.Single();
            TestAssert.Equal("RTX Lens - Debug Console", debugWindow.Title);
            debugWindow.Close();

            void PressF11(KeyModifiers keys)
            {
                restart.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F11, KeyModifiers = keys });
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            window.Close();
        }
    }
#endif

    public static void DebugConsoleScrollsAndKeepsOverrides(string? screenshotDirectory)
    {
        using var shell = CreateShell();
        var session = shell.Simulation;
        var wireView = session.Plugins.Single(plugin => plugin.Id == "wireview-pro2");
        wireView.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
        session.Enabled = true;

        var console = new App.Views.Simulation.DebugConsoleWindow(session, () => Task.CompletedTask) { Width = 880, Height = 630 };
        console.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var list = console.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "SimulationMetrics");
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var categories = console.GetVisualDescendants().OfType<TabControl>()
                .Single(tab => tab.Name == "SimulationMetricCategories");
            TestAssert.Equal("Pin currents", ((TabItem)categories.SelectedItem!).Header as string);
            TestAssert.Equal(6, list.ItemCount);
            TestAssert.False(console.GetVisualDescendants().OfType<SectionPanel>().Any(panel => Equals(panel.Header, "Metrics and overrides")),
                "The metric table and category tabs should sit outside a shared section.");
            var firstPin = wireView.Metrics.Single(metric => metric.Definition is { Channel: 1, Metric: SensorMetric.Current, Component: SensorComponent.GpuPin });
            firstPin.ModeIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Unavailable;
            Dispatcher.UIThread.RunJobs();
            var firstRow = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "P1 current"));
            TestAssert.Equal(2, firstRow.GetVisualDescendants().OfType<TextBlock>()
                .Count(text => text.Text == "Not reported" && text.Classes.Contains("unreported-reading")));
            TestAssert.True(scroll.Extent.Height > scroll.Viewport.Height, "The metric table should have a scrollable viewport.");
            TestAssert.True(list.GetVisualDescendants().OfType<ListBoxItem>().Count() < list.ItemCount,
                "The metric table should realize only visible rows.");

            for (var pass = 0; pass < 3; pass++)
            {
                scroll.Offset = new Vector(0, scroll.Extent.Height);
                Dispatcher.UIThread.RunJobs();
                TestAssert.True(scroll.Offset.Y > 0, "Scrolling should recycle the first metric rows.");

                var mode = list.GetVisualDescendants().OfType<ComboBox>()
                    .Single(control => AutomationProperties.GetName(control) == "P6 current mode");
                mode.SelectedIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Fixed;
                Dispatcher.UIThread.RunJobs();
                var value = list.GetVisualDescendants().OfType<NumericUpDown>()
                    .Single(control => AutomationProperties.GetName(control) == "P6 current override");
                value.Value = 8;
                Dispatcher.UIThread.RunJobs();
                var current = wireView.Metrics.Single(metric => metric.Definition is { Channel: 6, Metric: SensorMetric.Current, Component: SensorComponent.GpuPin });
                TestAssert.Equal(8d, current.Value);

                scroll.Offset = default;
                Dispatcher.UIThread.RunJobs();
                TestAssert.Equal(0d, scroll.Offset.Y);
            }

            SelectCategory("Pin voltages");
            TestAssert.Equal(6, list.ItemCount);
            TestAssert.True(list.GetVisualDescendants().OfType<ComboBox>()
                .Any(control => AutomationProperties.GetName(control) == "P1 voltage mode"), "Voltage rows should have their own tab.");
            var table = list.FindAncestorOfType<Border>()!;
            var pinTableHeight = table.Bounds.Height;
            SelectCategory("Faults");
            TestAssert.Equal(2, list.ItemCount);
            TestAssert.True(table.Bounds.Height < pinTableHeight, "The fault table should shrink to fit its two rows.");
            TestAssert.True(Math.Abs(scroll.Viewport.Height - scroll.Extent.Height) <= 1,
                "The fault list should fit its rows without extra space or a scrollbar.");
            SelectCategory("Pin currents");
            TestAssert.True(scroll.Extent.Height > scroll.Viewport.Height, "The pin table should still scroll in a short window.");

            // Avalonia can rebuild a cleared row with null when detaching the previous tab.
            TestAssert.True(list.ItemTemplate!.Build(null) is null, "Recycling a metric must leave its row empty.");
            var tabs = console.GetVisualDescendants().OfType<TabControl>().Single(tab => tab.Name == "SimulationPluginTabs");
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Multi-GPU"));
            Dispatcher.UIThread.RunJobs();
            var cards = console.GetVisualDescendants().OfType<ItemsControl>().Single(control => control.Name == "SimulatedGpuCards");
            TestAssert.Equal(3, cards.ItemCount);
            TestAssert.True(cards.ItemTemplate!.Build(null) is null, "Recycling a simulated GPU must leave its card empty.");
            session.Workstation.Enabled = true;
            console.Width = 1020;
            console.Height = 830;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(3, session.Workstation.Telemetry.Length);
            AvaloniaControlsTests.Capture(console, screenshotDirectory, "debug-multi-gpu.png");
            var toggles = cards.GetVisualDescendants().OfType<ToggleSwitch>()
                .Where(toggle => AutomationProperties.GetName(toggle) == "Simulate WireView").ToArray();
            TestAssert.Equal(3, toggles.Length);
            toggles[0].IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            var meter = session.Workstation.Cards[0].WireView.Editor;
            TestAssert.True(meter.Enabled, "The first GPU should own this meter.");
            var pinMode = cards.GetVisualDescendants().OfType<ComboBox>()
                .Single(control => AutomationProperties.GetName(control) == "P1 current mode");
            pinMode.SelectedIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Fixed;
            Dispatcher.UIThread.RunJobs();
            var pinOverride = cards.GetVisualDescendants().OfType<NumericUpDown>()
                .Single(control => AutomationProperties.GetName(control) == "P1 current override");
            pinOverride.Value = 8.75m;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(8.75, meter.Metrics.First(item => item.Definition.Metric == SensorMetric.Current).Value);
            var meters = shell.Dashboard.Panels.Single(panel => panel.IsWireView);
            TestAssert.Equal(2, meters.DeviceIds.Length);
            shell.Dashboard.SelectDevice(meters, meter.DeviceId);
            TestAssert.Equal(8.75, meters.Pins[0].Current);
            var gpu = shell.Dashboard.Panels.Single(panel => panel.IsNvidia);
            var astral = shell.Dashboard.Panels.Single(panel => panel.IsAsus);
            shell.Dashboard.SelectDevice(gpu, session.Workstation.Cards[1].Device.Id);
            TestAssert.Equal(session.Workstation.Cards[1].Device.Id, astral.DisplayedDeviceId);
            shell.Dashboard.SelectDevice(meters, meter.DeviceId);
            TestAssert.Equal(session.Workstation.Cards[0].Device.Id, gpu.DisplayedDeviceId);
            TestAssert.True(shell.Preferences.DisplayDevices is null, "Virtual devices must stay out of startup preferences.");
            TestAssert.True(shell.CanOpenWireViewSettings && meters.CanReadDevice, "A GPU's meter must have settings.");
            var settings = new WireViewDeviceWindow(shell, meters);
            settings.Show(console);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(settings.IsCurrent && meters.DeviceConfiguration is not null, "Settings should load for the selected meter.");
            shell.Dashboard.SelectDevice(meters, wireView.DeviceId);
            TestAssert.False(settings.IsCurrent, "Changing the selected meter must invalidate the previous editor.");
            settings.Close();
            shell.Dashboard.SelectDevice(meters, meter.DeviceId);
            var meterTabs = cards.GetVisualDescendants().OfType<TabControl>().Single(tab => tab.Name == "SimulationMetricCategories");
            meterTabs.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(console, screenshotDirectory, "debug-gpu-wireview.png");
            meterTabs.SelectedItem = meterTabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "Faults"));
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(2, cards.GetVisualDescendants().OfType<Button>().Count(button => AutomationProperties.GetName(button) == "Select fault bits"));
            toggles[0].IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(1, meters.DeviceIds.Length);
            session.Workstation.Enabled = false;
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(console.GetVisualDescendants().OfType<ListBox>()
                .Any(control => control.Name == "SimulationMetrics" && !ReferenceEquals(control, list)),
                "Switching plugins should display its own metric table.");
            tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(8d, wireView.Metrics.Single(metric => metric.Definition is { Channel: 6, Metric: SensorMetric.Current, Component: SensorComponent.GpuPin }).Value);
            console.Width = 1020;
            console.Height = 830;
            Dispatcher.UIThread.RunJobs();
            AvaloniaControlsTests.Capture(console, screenshotDirectory, "debug-console.png");
            SelectCategory("Faults");
            AvaloniaControlsTests.Capture(console, screenshotDirectory, "debug-console-faults.png");

            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, "MSI PSU"));
            Dispatcher.UIThread.RunJobs();
            var psuCategories = console.GetVisualDescendants().OfType<TabControl>()
                .Single(tab => tab.Name == "SimulationMetricCategories");
            var psuMetrics = console.GetVisualDescendants().OfType<ListBox>().Single(control => control.Name == "SimulationMetrics");
            TestAssert.True(psuCategories.Items.OfType<TabItem>().Select(item => item.Header as string)
                .SequenceEqual(["Connector 1", "Connector 2", "Connectors", "PSU"]),
                "The MSI PSU pin-current tabs should appear together before the connector totals.");
            TestAssert.Equal("Connector 1", ((TabItem)psuCategories.SelectedItem!).Header as string);
            AssertPsuConnector("1");

            psuCategories.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            AssertPsuConnector("2");

            void AssertPsuConnector(string connector)
            {
                TestAssert.Equal(6, psuMetrics.ItemCount);
                TestAssert.True(psuMetrics.Items.Cast<RTXLens.Debugging.ViewModels.DebugMetricViewModel>()
                    .All(metric => metric.Definition is { Component: SensorComponent.PsuPin, Metric: SensorMetric.Current } && metric.Definition.ConnectorId == connector),
                    $"The Connector {connector} tab should only show its own pin currents.");
            }

            void SelectCategory(string name)
            {
                categories.SelectedItem = categories.Items.OfType<TabItem>().Single(item => Equals(item.Header, name));
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            console.Close();
        }
    }

    public static void MatchesSingleGpuToActiveOutput(string? screenshots)
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        var session = shell.Simulation;
        var psu = session.Plugins.Single(item => item.Id == "msi-psu");
        var gpu = session.Plugins.Single(item => item.Id == "generic-nvidia");
        psu.ModeIndex = gpu.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
        foreach (var pin in psu.Metrics.Where(item => item.Definition.Component == SensorComponent.PsuPin))
        {
            pin.ModeIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Fixed;
            pin.Value = pin.Definition.ConnectorId == "2" ? 1 : 0;
        }

        session.Enabled = true;
        shell.RefreshPresentation(force: true);
        var view = new HardwareAssociationsView(shell);
        var owner = new Window { Width = 1140, Height = 750, Content = view };
        owner.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(null, shell.Dashboard.FindMsiGpu!(psu.DeviceId, "1"));
            TestAssert.Equal(gpu.DeviceId, shell.Dashboard.FindMsiGpu(psu.DeviceId, "2"));
            TestAssert.Equal(0, shell.Associations!.Settings.Links.Length);
            TestAssert.Equal(0, owner.OwnedWindows.Count);
            AvaloniaControlsTests.Capture(owner, screenshots, "automatic-connection.png");

            view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Verify connections").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count > 0);
            var wizard = owner.OwnedWindows.OfType<IdentificationWindow>().Single();
            var selected = wizard.GetVisualDescendants().OfType<CheckBox>().Single(check => check.IsChecked == true);
            TestAssert.True(selected.Content?.ToString()?.EndsWith("Connector 2") == true, "Only the active connector should be preselected.");
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-setup.png");
            wizard.Close();
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count == 0);

            var output = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input)?.EndsWith("Connector 2 GPU") == true);
            AvaloniaControlsTests.PumpUntil(() => output.IsEffectivelyEnabled);
            output.SelectedIndex = 2;
            var save = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Save associations");
            AvaloniaControlsTests.PumpUntil(() => save.IsEffectivelyEnabled);
            save.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => shell.Associations?.Settings.Links.Length == 1);
            var saved = shell.Associations!.Settings.Links.Single();
            owner.UpdateLayout();

            Button? Verify() => view.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => AutomationProperties.GetName(button) == "Verify connections");
            AvaloniaControlsTests.PumpUntil(() => Verify()?.IsEffectivelyEnabled == true);
            Verify()!.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count > 0);
            wizard = owner.OwnedWindows.OfType<IdentificationWindow>().Single();
            selected = wizard.GetVisualDescendants().OfType<CheckBox>().Single(check => check.IsChecked == true);
            TestAssert.True(selected.Content?.ToString()?.EndsWith("Connector 2") == true, "Verification should preselect the saved output.");

            // This simulated PSU has no probe signal. The review should preserve its existing assignment.
            wizard.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => wizard.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Text?.Contains("Still assigned to GPU 1") == true));
            TestAssert.Equal(saved, shell.Associations!.Settings.Links.Single());
            TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Connection not verified"),
                "Insufficient samples must be clearly distinguished from a verified assignment.");
            AvaloniaControlsTests.Capture(wizard, screenshots, "inconclusive-verification.png");
            wizard.Close();
        }
        finally
        {
            owner.Close();
        }
    }

    public static void VerifiesSingleGpuConnection(string? screenshots)
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        shell.Simulation.Enabled = true;
        var workstation = shell.Simulation.Workstation;
        workstation.Enabled = true;
        workstation.IdentificationPsu = true;
        foreach (var card in workstation.Cards.Where(card => card.Slot != 1).ToArray())
        {
            workstation.Remove(card);
        }

        var view = new HardwareAssociationsView(shell);
        var owner = new Window { Width = 1140, Height = 750, Content = view };
        owner.Show();
        try
        {
            Button Action(string name) => view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);
            var output = view.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input)?.EndsWith("Connector 1 GPU") == true);
            output.SelectedIndex = 2;
            AvaloniaControlsTests.PumpUntil(() => Action("Save associations").IsEffectivelyEnabled);
            Action("Save associations").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => shell.Associations?.Settings.Links.Length == 1 &&
                view.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Verify connections" && button.IsEffectivelyEnabled));
            var saved = shell.Associations!.Settings.Links.Single();
            Action("Verify connections").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count > 0);
            var wizard = owner.OwnedWindows.OfType<IdentificationWindow>().Single();
            Button Find(string name) => wizard.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);
            wizard.UpdateLayout();
            var size = wizard.ClientSize;
            var details = Find("Test details");
            var point = details.TranslatePoint(new Point(details.Bounds.Width / 2, details.Bounds.Height / 2), wizard)!.Value;
            for (var click = 0; click < 4; click++)
            {
                wizard.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                wizard.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                wizard.UpdateLayout();
                TestAssert.Equal(size, wizard.ClientSize);
                var popup = wizard.OwnedWindows.OfType<Window>().Single();
                TestAssert.Equal("Test details", popup.Title);
                TestAssert.True(wizard.IsEffectivelyEnabled, "Opening details must leave the stop button available.");
                popup.Close();
                AvaloniaControlsTests.PumpUntil(() => wizard.OwnedWindows.Count == 0);
            }

            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-psu-setup.png");
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => wizard.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "100 W target"));
            wizard.UpdateLayout();
            TestAssert.Equal(size, wizard.ClientSize);
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-psu-running.png");
            AvaloniaControlsTests.PumpUntil(() => Find("Start check").Command!.CanExecute(null));
            TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Connection verified"),
                "A matching connector should retain the existing assignment.");
            TestAssert.True(!Find("Use selected matches").IsVisible, "A verified assignment needs no edits.");
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-verified.png");
            AvaloniaControlsTests.InvokeButton(Find("Test details"));
            wizard.UpdateLayout();
            TestAssert.Equal(size, wizard.ClientSize);
            var info = wizard.OwnedWindows.OfType<Window>().Single();
            TestAssert.True(!info.CanResize && !info.CanMaximize && info.SizeToContent == SizeToContent.Manual,
                "Test details should have a fixed size.");
            TestAssert.True(!info.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetName(button) == "Maximize" && button.IsEffectivelyVisible), "Test details should hide Maximize.");
            AvaloniaControlsTests.Capture(info, screenshots, "connection-details.png");
            info.Close();

            AvaloniaControlsTests.InvokeButton(Find("Check again"));
            wizard.GetVisualDescendants().OfType<CheckBox>().Single(check => check.Content as string == "Connector 2").IsChecked = true;
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => Find("Start check").Command!.CanExecute(null));
            AvaloniaControlsTests.PumpUntil(() => wizard.ClientSize.Height > size.Height);
            wizard.UpdateLayout();
            TestAssert.Equal(size.Width, wizard.ClientSize.Width);
            var results = wizard.GetVisualDescendants().OfType<ScrollViewer>().First();
            TestAssert.True(results.Extent.Height <= results.Viewport.Height + 1, "Both connector results and the map should fit above the footer.");
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-mixed.png");

            wizard.Width = wizard.MinWidth;
            wizard.RequestedThemeVariant = ThemeVariant.Light;
            AvaloniaControlsTests.PumpUntil(() => wizard.ClientSize.Width == wizard.MinWidth);
            wizard.UpdateLayout();
            var compact = wizard.ClientSize;
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-compact.png");
            AvaloniaControlsTests.InvokeButton(Find("Check again"));
            TestAssert.True(Find("Start check").IsVisible, "Retry should restore setup.");
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-light-setup.png");
            var observe = wizard.GetVisualDescendants().OfType<RadioButton>().Single(item => AutomationProperties.GetName(item) == "Observe activity");
            observe.IsChecked = true;
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => Find("Stop test").IsVisible);
            wizard.UpdateLayout();
            TestAssert.Equal(compact, wizard.ClientSize);
            TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Observing activity"),
                "Retry should respect the selected method.");
            AvaloniaControlsTests.InvokeButton(Find("Stop test"));
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count == 0);
            TestAssert.Equal(saved, shell.Associations!.Settings.Links.Single());
        }
        finally
        {
            owner.Close();
        }
    }

    public static void DistinguishesConnectionOutcomes(string? screenshots)
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        var session = shell.Simulation;
        session.Plugins.Single(item => item.Id == "msi-psu").ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
        session.Enabled = true;
        var workstation = session.Workstation;
        workstation.Enabled = true;
        workstation.IdentificationPsu = true;
        workstation.Cards[0].WireView.Editor.Enabled = true;
        workstation.Cards[1].WireView.Editor.Enabled = true;
        shell.RefreshPresentation(force: true);
        var owner = new Window { Width = 1140, Height = 750, Content = new HardwareAssociationsView(shell) };
        owner.Show();
        try
        {
            AvaloniaControlsTests.PumpUntil(() => shell.Associations is not null);
            var overview = shell.Associations!;
            var devices = overview.Inventory.Devices;
            var meters = devices.Where(device => device.PluginId == "wireview-pro2").ToArray();
            var identification = IdentifyDisplayWindow.OpenAsync(owner, shell, meters);
            var prompt = owner.OwnedWindows.OfType<Window>().Single();
            AvaloniaControlsTests.InvokeButton(prompt.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Identify"));
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.OfType<IdentifyDisplayWindow>().Any());
            var display = owner.OwnedWindows.OfType<IdentifyDisplayWindow>().Single();
            display.UpdateLayout();
            TestAssert.Equal(SizeToContent.Manual, display.SizeToContent);
            TestAssert.True(!display.CanMaximize && !display.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetName(button) == "Maximize" && button.IsEffectivelyVisible), "Identify WireView should hide Maximize.");
            var swatches = display.GetVisualDescendants().OfType<Border>().Where(border =>
                AutomationProperties.GetName(border) is "Green" or "Purple").ToArray();
            TestAssert.Equal(2, swatches.Length);
            TestAssert.Equal(Color.Parse("#007338"), ((ISolidColorBrush)swatches[0].Background!).Color);
            TestAssert.Equal(Color.Parse("#8224BC"), ((ISolidColorBrush)swatches[1].Background!).Color);
            TestAssert.True(!display.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text is "Green" or "Purple"),
                "Show the WireView colors directly in the countdown.");
            var countdown = display.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "15 s");
            var width = display.ClientSize.Width;
            using (var expiry = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                Dispatcher.UIThread.MainLoop(expiry.Token);
            }

            TestAssert.True(countdown.Text != "15 s", "The display countdown should advance.");
            display.UpdateLayout();
            TestAssert.Equal(width, display.ClientSize.Width);
            AvaloniaControlsTests.Capture(display, screenshots, "identify-wireview.png");
            display.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Restore now").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => identification.IsCompletedSuccessfully);

            var psu = devices.Single(device => device.DeviceId == "debug-psu");
            var second = devices.Single(device => device.PluginId == "msi-psu" && device != psu);
            var labels = new Dictionary<MonitorSource, string>();
            var links = new Dictionary<MonitorSource, HardwareLink>();

            void Add(HardwareDevice device, string? connector, int slot)
            {
                var source = new MonitorSource(device.PluginId, device.HardwareId!, connector);
                labels.Add(source, connector is null ? $"{device.Name} · {device.DeviceId.ToUpperInvariant()}" : $"{device.Name} · Connector {connector}");
                links.Add(source, new(source, workstation.Cards[slot - 1].HardwareId, "Manual", default));
            }

            void Check(string title, string file)
            {
                var wizard = new IdentificationWindow(shell, overview, labels, links);
                wizard.Show(owner);
                var run = wizard.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Start check");
                run.Command!.Execute(null);
                AvaloniaControlsTests.PumpUntil(() => run.Command!.CanExecute(null));
                wizard.UpdateLayout();
                TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == title),
                    $"Expected {title}. " + string.Join(" / ", wizard.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text)));
                if (title == "1 of 5 connections not verified")
                {
                    var choices = wizard.GetVisualDescendants().OfType<ComboBox>();
                    TestAssert.Equal("MSI PSU · Connector 1", choices.Single(item => AutomationProperties.GetName(item) == "Monitor shown").SelectedItem);
                    TestAssert.Equal(2, choices.Single(item => AutomationProperties.GetName(item) == "GPU shown").SelectedIndex);

                    AvaloniaControlsTests.InvokeButton(wizard.GetVisualDescendants().OfType<Button>().Single(button =>
                        AutomationProperties.GetName(button) == "Test details"));
                    var details = wizard.OwnedWindows.OfType<Window>().Single();
                    details.UpdateLayout();
                    var scroll = details.GetVisualDescendants().OfType<ScrollViewer>().Single();
                    TestAssert.True(details.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.Text?.StartsWith("GPU 3 · Median power") == true), "The third GPU should have a power summary.");
                    TestAssert.True(scroll.Extent.Height <= scroll.Viewport.Height, "Three GPU summaries should fit without scrolling.");
                    AvaloniaControlsTests.Capture(details, screenshots, "connection-details-multi.png");
                    details.Close();
                }

                if (title == "Verification interrupted")
                {
                    TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("GPU 3 · Bus 83 · Missing") == true),
                        "The missing GPU should be identified in the previous assignments.");
                    TestAssert.True(wizard.GetVisualDescendants().OfType<Button>().Any(button =>
                        AutomationProperties.GetName(button) == "Refresh devices" && button.IsEffectivelyVisible), "Inventory changes require a refresh.");
                }

                AvaloniaControlsTests.Capture(wizard, screenshots, file);
                wizard.Close();
            }

            Add(psu, "1", 2);
            Check("Assignment mismatch", "connection-mismatch.png");
            links.Clear();
            Check("Suggested connection", "connection-suggested.png");
            labels.Clear();
            Add(meters[0], null, 1);
            Add(meters[1], null, 2);
            Add(psu, "1", 1);
            Add(psu, "2", 2);
            Check("All 4 connections verified", "multi-verified.png");
            Add(second, "1", 3);
            Check("1 of 5 connections not verified", "multi-unverified.png");
            workstation.Remove(workstation.Cards.Last());
            Check("Verification interrupted", "connection-incomplete.png");
            TestAssert.Equal(0, shell.Associations!.Settings.Links.Length);
        }
        finally
        {
            owner.Close();
        }
    }

    public static void SynchronizesUnnamedWireViews()
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        shell.Simulation.Enabled = true;
        var workstation = shell.Simulation.Workstation;
        workstation.Enabled = true;
        foreach (var card in workstation.Cards)
        {
            card.WireView.Editor.Enabled = true;
        }

        var dashboard = shell.Dashboard;
        var meters = dashboard.Panels.Single(panel => panel.IsWireView);
        var nvidia = dashboard.Panels.Single(panel => panel.IsNvidia);
        dashboard.SelectedPanel = meters;
        var theme = Application.Current!.RequestedThemeVariant;
        var view = new HardwareAssociationsView(shell);
        var owner = new Window { Width = 1450, Height = 900, Content = view };
        owner.Show();

        try
        {
            var choices = view.GetVisualDescendants().OfType<ComboBox>()
                .Where(input => AutomationProperties.GetName(input)?.Contains("WireView") == true).ToArray();
            TestAssert.Equal(3, choices.Length);
            for (var index = 0; index < choices.Length; index++)
            {
                choices[index].SelectedIndex = index + 2;
            }

            var save = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Save associations");
            save.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => shell.Associations?.Settings.Links.Length == 3);
            owner.Content = new HardwarePage(meters, shell);
            Dispatcher.UIThread.RunJobs();
            var picker = owner.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == $"{meters.Name} device");
            shell.SetPreferences(shell.Preferences with { SynchronizeDevices = false });
            var third = workstation.Cards[2];
            picker.SelectedIndex = Array.IndexOf(meters.DeviceIds, third.WireView.Editor.DeviceId);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(third.WireView.Editor.DeviceId, meters.DisplayedDeviceId);
            shell.SetPreferences(shell.Preferences with { SynchronizeDevices = true });
            shell.RefreshPresentation(force: true);
            TestAssert.Equal(third.Device.Id, nvidia.DisplayedDeviceId);
            TestAssert.Equal("GPU 3 · Gigabyte RTX 5080", dashboard.GpuStatus.DeviceText);
            dashboard.SelectedPanel = nvidia;
            shell.RefreshPresentation(force: true);
            TestAssert.Equal("GPU 3 · Gigabyte RTX 5080", dashboard.GpuStatus.DeviceText);
            dashboard.SelectedPanel = meters;

            picker.SelectedIndex = Array.IndexOf(meters.DeviceIds, workstation.Cards[1].WireView.Editor.DeviceId);
            Dispatcher.UIThread.RunJobs();
            shell.RefreshPresentation(force: true);
            TestAssert.Equal(workstation.Cards[1].Device.Id, nvidia.DisplayedDeviceId);
            TestAssert.Equal(workstation.Cards[1].Device.Id, dashboard.Panels.Single(panel => panel.IsAsus).DisplayedDeviceId);
        }
        finally
        {
            owner.Close();
            Application.Current!.RequestedThemeVariant = theme;
        }
    }

    public static void AssignsVirtualWireViews(string? screenshots)
    {
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(_ => "{}")) { BaseAddress = address });
        var session = shell.Simulation;
        session.Enabled = true;
        var workstation = session.Workstation;
        workstation.Enabled = true;
        workstation.Cards[0].WireView.Editor.Enabled = true;
        workstation.Cards[1].WireView.Editor.Enabled = true;

        var view = new HardwareAssociationsView(shell);
        var owner = new Window { Width = 1140, Height = 750, Content = view };
        owner.Show();
        try
        {
            var meters = view.GetVisualDescendants().OfType<ComboBox>()
                .Where(input => AutomationProperties.GetName(input)?.Contains("WireView") == true).ToArray();
            TestAssert.Equal(2, meters.Length);
            view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Check connections").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count > 0);
            var wizard = owner.OwnedWindows.OfType<IdentificationWindow>().Single();
            Button Find(string name) => wizard.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => wizard.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "100 W target"));
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-running.png");
            AvaloniaControlsTests.PumpUntil(() => Find("Start check").Command!.CanExecute(null));
            wizard.UpdateLayout();
            TestAssert.True(Find("Use selected matches").IsVisible, string.Join(" / ", wizard.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text)));
            var results = wizard.GetVisualDescendants().OfType<CheckBox>().Where(check => check.Content?.ToString()?.Contains('→') == true).ToArray();
            TestAssert.Equal(2, results.Length);
            var inspect = wizard.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button)?.StartsWith("Show readings for WireView") == true).ToArray();
            AvaloniaControlsTests.InvokeButton(inspect[1]);
            TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.StartsWith("GPU 2 · Bus") == true),
                "Selecting a WireView should display its matched GPU.");
            TestAssert.True(results.All(check => check.IsChecked == false), "Suggestions require confirmation.");
            foreach (var result in results)
            {
                result.IsChecked = true;
            }
            AvaloniaControlsTests.Capture(wizard, screenshots, "check-connections.png");
            AvaloniaControlsTests.InvokeButton(Find("Use selected matches"));
            AvaloniaControlsTests.PumpUntil(() => meters[0].SelectedIndex == 2 && meters[1].SelectedIndex == 3);
            TestAssert.Equal(0, shell.Associations!.Settings.Links.Length);
            var save = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Save associations");
            save.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => shell.Associations?.Settings.Links.Length == 2);
            TestAssert.Equal(2, shell.Associations!.Settings.Links.Select(item => item.GpuId).Distinct().Count());
            AvaloniaControlsTests.Capture(owner, screenshots, "hardware-associations.png");
            workstation.IdentificationPsu = true;
            workstation.Reorder();
            view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Refresh").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => view.GetVisualDescendants().OfType<ComboBox>().Count() == 4);
            var linked = shell.Associations!.Resolve("wireview-pro2", "debug-wireview-gpu-1");
            TestAssert.Equal(workstation.Cards.Single(item => item.Slot == 1).HardwareId, linked?.HardwareId);

            var start = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Check connections");
            AvaloniaControlsTests.PumpUntil(() => start.IsEffectivelyEnabled);
            start.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count > 0);
            wizard = owner.OwnedWindows.OfType<IdentificationWindow>().Single();
            foreach (var source in wizard.GetVisualDescendants().OfType<CheckBox>())
            {
                source.IsChecked = true;
            }

            AvaloniaControlsTests.Capture(wizard, screenshots, "multi-setup.png");
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => Find("Start check").Command!.CanExecute(null));
            TestAssert.True(wizard.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "2 verified · 2 suggested"),
                "The two saved WireViews should be verified while both PSU outputs await approval.");
            AvaloniaControlsTests.InvokeButton(Find("Show readings for Virtual MSI PSU · Connector 2"));
            AvaloniaControlsTests.Capture(wizard, screenshots, "multi-psu.png");
            TestAssert.Equal(2, shell.Associations!.Settings.Links.Length);

            AvaloniaControlsTests.InvokeButton(Find("Check again"));
            Find("Start check").Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => wizard.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "100 W target"));
            var removed = workstation.Cards.Single(item => item.Slot == 3);
            workstation.Remove(removed);
            AvaloniaControlsTests.PumpUntil(() => Find("Start check").Command!.CanExecute(null));
            wizard.UpdateLayout();
            TestAssert.True(Find("Refresh devices").IsEffectivelyVisible && !Find("Use selected matches").IsVisible,
                "An interrupted check cannot offer to apply partial results.");
            var gpu = wizard.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "GPU shown");
            TestAssert.Equal(0, gpu.SelectedIndex);
            AvaloniaControlsTests.Capture(wizard, screenshots, "connection-interrupted-readings.png");
            var sourcePicker = wizard.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Monitor shown");
            sourcePicker.SelectedIndex = 1;
            TestAssert.Equal(2, gpu.SelectedIndex);
            AvaloniaControlsTests.InvokeButton(Find("Refresh devices"));
            AvaloniaControlsTests.PumpUntil(() => owner.OwnedWindows.Count == 0 &&
                shell.Associations!.Inventory.Devices.All(device => device.HardwareId != removed.HardwareId));
            TestAssert.Equal(2, shell.Associations!.Settings.Links.Length);
        }
        finally
        {
            owner.Close();
        }
    }

    public static void MultiGpuWarningDevicesFollowTheWorkstation()
    {
        const string plugin = "asus-astral";
        var profile = new DeviceWarningProfile { Id = "astral", Name = "Astral", PluginId = plugin };
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090);
        var catalog = new DeviceWarningProfileCatalog([profile], [new(plugin, "gpu", "Installed")], limits, limits, "5090", new());
        var writes = 0;
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(request =>
        {
            if (request.Method != HttpMethod.Get)
            {
                writes++;
            }

            return System.Text.Json.JsonSerializer.Serialize(catalog, ClientJsonContext.Default.DeviceWarningProfileCatalog);
        })) { BaseAddress = address });
        var session = shell.Simulation;
        session.Enabled = true;
        AvaloniaControlsTests.PumpUntil(() => session.SavedWarningProfilesStatus == "1 enabled saved warning profile loaded.");
        var editor = new DeviceWarningProfilesView(shell);
        var owner = new Window { Content = editor };
        owner.Show();
        try
        {
            var device = editor.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Device");
            AvaloniaControlsTests.PumpUntil(() => device.ItemCount == 2);
            TestAssert.Equal("All detected devices", device.SelectedItem as string);
            var workstation = session.Workstation;
            workstation.Enabled = true;
            TestAssert.Equal(4, device.ItemCount);
            var powerTarget = editor.GetVisualDescendants().OfType<ComboBox>().Single(input => AutomationProperties.GetName(input) == "Target GPU");
            TestAssert.Equal("Associated GPU", powerTarget.SelectedItem as string);
            workstation.Add(true);
            var added = workstation.Cards.Last();
            TestAssert.Equal(5, device.ItemCount);
            device.SelectedItem = device.Items.Cast<string>().Single(item => item.Contains(added.Device.Id));
            workstation.Reorder();
            TestAssert.True(device.SelectedItem!.ToString()!.Contains(added.Device.Id), "Reordering must keep the draft target.");
            var save = editor.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Save profile configuration");
            TestAssert.True(save.IsEnabled, "An explicit virtual target should be editable.");
            save.Command!.Execute(null);
            AvaloniaControlsTests.PumpUntil(() => session.WorkstationCatalog!.Profiles.Single().DeviceId == added.Device.Id);
            added.Connected = false;
            TestAssert.True(device.SelectedItem!.ToString()!.Contains("unavailable"), "An offline selection must not follow another device.");
            added.Connected = true;
            TestAssert.True(device.SelectedItem!.ToString()!.Contains("Virtual GPU"), "Reconnect must restore the device name.");
            workstation.Enabled = false;
            AvaloniaControlsTests.PumpUntil(() => device is { ItemCount: 2, SelectedIndex: 0 });
            TestAssert.Equal(0, writes);
        }
        finally { owner.Close(); }
    }

    public static void SimulationUsesSavedMsiConnectorProfile()
    {
        const string pluginId = "msi-psu";
        var limits = ConnectorWarningLimits.From(SettingsProfile.Rtx5090) with { OvercurrentAmperes = 7, OvercurrentMilliseconds = 1500 };
        var policy = new RTXLens.Contracts.Warnings.WarningPolicy { ClearAfterSeconds = 2 };
        var profile = new DeviceWarningProfile
        {
            Id = "msi-connector-2", Name = "Test Connector 2", PluginId = pluginId, ConnectorId = "2",
            DeviceId = "test-physical-msi", Limits = limits, NotificationPolicy = policy
        };
        var offline = new DeviceWarningProfile
        {
            Id = "offline-wireview", Name = "Offline WireView", PluginId = "wireview-pro2", Enabled = false
        };
        var catalog = new DeviceWarningProfileCatalog([profile, offline], [new(pluginId, profile.DeviceId!, "Test MSI")],
            ConnectorWarningLimits.From(SettingsProfile.Rtx5090), ConnectorWarningLimits.From(SettingsProfile.Rtx5080), "5090", new());
        using var shell = CreateShell(address => new HttpClient(new JsonResponseHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/warning-profiles", StringComparison.Ordinal)
                ? System.Text.Json.JsonSerializer.Serialize(catalog, ClientJsonContext.Default.DeviceWarningProfileCatalog)
                : "{}")) { BaseAddress = address });

        var editor = new DeviceWarningProfilesView(shell);
        var owner = new Window();
        owner.Show();
        try
        {
            var session = shell.Simulation;
            var plugin = session.Plugins.Single(item => item.Id == pluginId);
            plugin.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
            session.Enabled = true;
            AvaloniaControlsTests.PumpUntil(() => session.SavedWarningProfilesStatus == "1 enabled saved warning profile loaded.");
            owner.Content = editor;
            AvaloniaControlsTests.PumpUntil(() => editor.GetVisualDescendants().OfType<ComboBox>()
                .Any(input => AutomationProperties.GetName(input) == "Warning profile" && input.ItemCount == 2));

            var selector = editor.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input) == "Warning profile");
            AvaloniaControlsTests.PumpUntil(() => selector.ItemCount == 2 && selector.SelectedItem?.ToString() == profile.Name);
            TestAssert.True(editor.GetVisualDescendants().OfType<ContentControl>().Any(control =>
                control is { IsVisible: true, Content: "Simulation uses saved warning profiles. Saving changes updates live monitoring too." }),
                "The editor must keep showing service profiles while simulation is enabled.");

            ComboBox Picker(string name) => editor.GetVisualDescendants().OfType<ComboBox>()
                .Single(input => AutomationProperties.GetName(input) == name);
            var source = Picker("Reading source");
            var connector = Picker("PSU connector");
            TestAssert.Equal("MSI PSU", (string)source.SelectedItem!);
            TestAssert.Equal("Connector 2", (string)connector.SelectedItem!);
            TestAssert.Equal(1, source.ItemCount);
            var wireView = session.Plugins.Single(item => item.Id == "wireview-pro2");
            wireView.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
            TestAssert.True(source.Items.Contains("WireView Pro II (simulated)"), "Only explicit simulation makes absent hardware selectable.");
            source.SelectedItem = "WireView Pro II (simulated)";
            TestAssert.Equal(-1, connector.SelectedIndex);
            TestAssert.Equal(0, connector.ItemCount);

            wireView.Installed = false;
            TestAssert.Equal(1, source.ItemCount);
            TestAssert.Equal("MSI PSU", (string)source.SelectedItem!);
            TestAssert.Equal("Connector 2", (string)connector.SelectedItem!);
            selector.SelectedIndex = 1;
            TestAssert.Equal("WireView Pro II (unavailable)", (string)source.SelectedItem!);
            selector.SelectedIndex = 0;
            TestAssert.Equal(1, source.ItemCount);

            var simulated = new RTXLens.Debugging.DebugSession { Enabled = true };
            simulated.SetWarningProfiles(catalog, null);
            var msi = simulated.Plugins.Single(item => item.Id == pluginId);
            msi.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
            var now = DateTimeOffset.UtcNow;
            var first = msi.Metrics.Single(metric => metric.Definition is { ConnectorId: "1", Channel: 1, Metric: SensorMetric.Current });
            var second = msi.Metrics.Single(metric => metric.Definition is { ConnectorId: "2", Channel: 1, Metric: SensorMetric.Current });
            first.ModeIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Fixed;
            first.Value = 9;
            TestAssert.False(simulated.Compose(now).Snapshot.Warnings!.States.Any(state => state.ProfileId == profile.Id),
                "Connector 1 must not trigger the saved Connector 2 profile.");
            second.ModeIndex = (int)RTXLens.Debugging.Models.DebugMetricMode.Fixed;
            second.Value = 8;
            TestAssert.False(simulated.Compose(now.AddMilliseconds(1000)).Snapshot.Warnings!.States
                .Any(state => state.TypeId.EndsWith("/monitor-overcurrent", StringComparison.Ordinal)), "The saved delay must elapse first.");
            var fired = simulated.Compose(now.AddMilliseconds(2500)).Snapshot.Warnings!.States
                .Single(state => state.ProfileId == profile.Id && state.TypeId.EndsWith("/monitor-overcurrent", StringComparison.Ordinal));
            TestAssert.Equal("2", fired.ConnectorId);
            TestAssert.Equal(policy, fired.Policy);
            TestAssert.Equal(7d, fired.Thresholds.Single(threshold => threshold.Title == "Pin overcurrent").Limit);

            second.Value = 0;
            var recovering = simulated.Compose(now.AddMilliseconds(2600)).Snapshot.Warnings!.States.Single(state => state.Id == fired.Id);
            TestAssert.Equal(Contracts.Warnings.WarningPhase.Recovering, recovering.Phase);
            TestAssert.False(simulated.Compose(now.AddMilliseconds(4700)).Snapshot.Warnings!.States.Any(state => state.Id == fired.Id),
                "The simulated warning must honor the saved clear duration.");
        }
        finally { owner.Close(); }
    }

    public static void SimulationCanEditWireViewAndReturnsToLiveOnClose()
    {
        using var shell = CreateShell();
        var live = shell.Api;
        var liveEditor = shell.Configuration;
        var owner = new Window();
        owner.Show();
        try
        {
            shell.RevealDebugConsole();
            shell.OpenDebugConsole(owner);
            var console = owner.OwnedWindows.Single();
            var wire = shell.Simulation.Plugins.Single(plugin => plugin.Id == "wireview-pro2");
            wire.ModeIndex = (int)RTXLens.Debugging.Models.DebugSourceMode.Simulated;
            shell.Simulation.Enabled = true;
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(shell.IsSimulation && !ReferenceEquals(shell.Api, live), "Simulation should replace the live API.");
            TestAssert.True(!ReferenceEquals(shell.Configuration, liveEditor), "Simulation should use a separate configuration draft.");

            var panel = shell.Dashboard.Panels.Single(item => item.IsWireView);
            TestAssert.True(panel.DeviceConfiguration is not null, "The first reporting frame should load the WireView limit before opening Device settings.");
            shell.RefreshPresentation(force: true);
            TestAssert.True(panel.Pins[0].Current is not null && panel.Pins[0].Headroom != "—", "Headroom should be available on the dashboard.");
            var config = shell.Api.GetWireViewConfigurationAsync(wire.DeviceId, CancellationToken.None).GetAwaiter().GetResult();
            var editor = new WireViewSettingsEditor(config);
            var window = new Window { Content = editor.Content };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                TestAssert.Equal(config, editor.Read());
                var controls = window.GetVisualDescendants().ToArray();
                var name = controls.OfType<TextBox>().Single(input => AutomationProperties.GetName(input) == "Device name");
                name.Text = "Fixture WireView";
                var numeric = controls.OfType<ValidatedNumberInput>()
                    .Single(input => AutomationProperties.GetName(input) == "Per-pin overcurrent threshold (Amps)");
                numeric.Text = "999";
                TestAssert.Throws<ArgumentException>(() => editor.Read());
                numeric.Text = 8.7m.ToString(System.Globalization.CultureInfo.CurrentCulture);

                var saved = shell.Api.ApplyWireViewConfigurationAsync(wire.DeviceId, editor.Read(), CancellationToken.None).GetAwaiter().GetResult();
                TestAssert.Equal("Fixture WireView", saved.FriendlyName);
                TestAssert.Equal(8.7, saved.WireOcpFaultThresholdA);
            }
            finally
            {
                window.Close();
            }

            console.Close();
            TestAssert.True(!shell.IsSimulation && ReferenceEquals(shell.Api, live), "Closing the console should restore the live API.");
            TestAssert.True(ReferenceEquals(shell.Configuration, liveEditor), "Closing the console should restore the live configuration draft.");
            TestAssert.Equal(0, wire.ModeIndex);
        }
        finally
        {
            owner.Close();
        }
    }
#endif

    public static void WarningButtonsSelectTheAffectedWireView(string? screenshots)
    {
        using var shell = CreateShell();
        const string wire = "wireview-pro2";
        var now = DateTimeOffset.UtcNow;
        shell.Dashboard.SetCatalog(new PluginCatalog(1,
        [
            new PluginInfo(wire, "WireView Pro II", true, PluginState.Ready, now, null,
                [PluginCapability.DeviceConfigurationRead, PluginCapability.FaultClear])
        ]));

        var states = new[] { Alarm("one", "com3"), Alarm("two", "com4"), Alarm("three", "com4") };
        var snapshot = new SensorSnapshot(1, 1, now, [Fault("com3")], [new PluginHealth(wire, PluginState.Ready, now, null)], [])
        {
            AdditionalSensors = [Fault("com4")],
            Warnings = new("fixture", 1, true, states)
        };
        shell.Dashboard.Apply(snapshot, shell.Preferences, now);
        var window = new ShellWindow(shell) { Width = 1360, Height = 820 };
        window.Show();
        try
        {
            window.ShowCurrentWarnings();
            Dispatcher.UIThread.RunJobs();
            var links = window.GetVisualDescendants().OfType<WarningUI.WireViewWarningLinks>().Single();
            var buttons = links.Children.OfType<Button>().ToArray();
            TestAssert.Equal(2, buttons.Length);
            TestAssert.Equal(buttons[0].Bounds.Y, buttons[1].Bounds.Y);
            TestAssert.True(buttons[1].Bounds.X >= buttons[0].Bounds.Right, "Each affected meter has a separate horizontal button.");
            AvaloniaControlsTests.Capture(window, screenshots, "wireview-warning-buttons.png");
            AvaloniaControlsTests.InvokeButton(buttons[1]);
            Dispatcher.UIThread.RunJobs();
            var panel = shell.Dashboard.SelectedPanel!;
            TestAssert.Equal("com4", panel.DisplayedDeviceId);
            TestAssert.True(panel is { CanReadDevice: true, ShowClearFaults: true }, "Secondary meters should have their own actions.");
            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(box =>
                AutomationProperties.GetName(box) == panel.Name + " device");
            TestAssert.Equal("COM4", picker.SelectedItem as string);
            window.ShowCurrentWarnings();
            Dispatcher.UIThread.RunJobs();
            var page = window.GetVisualDescendants().OfType<WarningsPage>().Single();
            AvaloniaControlsTests.InvokeButton(page.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "WireView · COM3")));
            TestAssert.Equal("com3", panel.DisplayedDeviceId);

            string? opened = null;
            var popup = new WarningUI.WarningPopup(window.ShowCurrentWarnings, device => opened = device);
            popup.Update(states);
            popup.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var popupLinks = popup.GetVisualDescendants().OfType<WarningUI.WireViewWarningLinks>().Single();
                TestAssert.Equal(2, popupLinks.Children.Count);
                AvaloniaControlsTests.InvokeButton((Button)popupLinks.Children[1]);
                TestAssert.Equal("com4", opened);
                AvaloniaControlsTests.Capture(popup, screenshots, "wireview-warning-popup.png");
            }
            finally
            {
                popup.Close();
            }
        }
        finally
        {
            window.Close();
        }

        return;

        SensorReading Fault(string id) => new(new SensorIdentity(wire, id, SensorComponent.MonitorBoard, SensorMetric.FaultStatus),
            SensorUnits.For(SensorMetric.FaultStatus), 8, now);

        Contracts.Warnings.WarningState Alarm(string id, string device) => new(id, wire, device, "fault", "WireView firmware fault",
            "Overcurrent", Contracts.Warnings.WarningPhase.Active, id, now, new(), 1, now);
    }

    public static void UpdatesRealHardwareViewsFromFixtureFrames()
    {
        using var shell = CreateShell();

        const string wireView = "wireview-pro2";
        const string nvidia = "generic-nvidia";
        var now = DateTimeOffset.UtcNow;
        shell.Dashboard.SetCatalog(new PluginCatalog(1,
        [
            new PluginInfo(wireView, "WireView", true, PluginState.Ready, now, null, []),
            new PluginInfo("asus-astral", "ROG Astral", true, PluginState.Ready, now, null, []),
            new PluginInfo(nvidia, "Nvidia", true, PluginState.Ready, now, null, [])
        ]));

        shell.Dashboard.Apply(Frame(1, 2), shell.Preferences, now);
        var panel = shell.Dashboard.ReportingPanels.Single(item => item.Id == wireView);
        var window = new Window { Width = 1450, Height = 900, Content = new HardwarePage(panel, shell) };
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            var pin = window.GetVisualDescendants().OfType<PinBar>().Single(bar => bar.Label == "P1");
            TestAssert.Equal(0.2, pin.FillFraction);
            TestAssert.True(window.GetVisualDescendants().OfType<SectionPanel>().Any(section => Equals(section.Header, "GPU status")),
                "The WireView dashboard should host the shared GPU status panel.");

            shell.Dashboard.Apply(Frame(2, 4), shell.Preferences, now);
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal(0.4, pin.FillFraction);
            TestAssert.True(window.GetVisualDescendants().OfType<PinBar>().Contains(pin),
                "A new frame should update the existing pin visual.");

            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(box =>
                AutomationProperties.GetName(box) == panel.Name + " device");
            TestAssert.False(picker.IsVisible, "A single device does not need a selector.");
            var other = Frame(2, 7).Sensors.Where(item => item.Identity.PluginId == wireView)
                .Select(item => item with { Identity = item.Identity with { DeviceId = "com99" } });
            shell.Dashboard.Apply(Frame(2, 4) with { AdditionalSensors = [.. other] }, shell.Preferences, now);
            Dispatcher.UIThread.RunJobs();
            TestAssert.True(picker is { IsVisible: true, ItemCount: 2 }, "Both reporting WireViews should be selectable.");
            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            TestAssert.Equal("com99", panel.DisplayedDeviceId);
            TestAssert.Equal(0.7, pin.FillFraction);
            shell.Dashboard.Apply(Frame(2, 4), shell.Preferences, now);
            Dispatcher.UIThread.RunJobs();
            TestAssert.False(picker.IsVisible, "The picker should disappear when a device disconnects.");
            TestAssert.Equal(0.4, pin.FillFraction);

            foreach (var id in new[] { wireView, "asus-astral", nvidia })
            {
                window.Content = new HardwarePage(shell.Dashboard.Panels.Single(item => item.Id == id), shell);
                foreach (var show in new[] { false, true, false })
                {
                    shell.Dashboard.Apply(Frame(3, 4, show), shell.Preferences with { ShowInternalClocksOnGpuStatusPanels = show }, now);
                    Dispatcher.UIThread.RunJobs();
                    var labels = window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                        .Select(text => text.Text).ToArray();
                    TestAssert.Equal(show || id == nvidia, labels.Contains("Crossbar clock"));
                    TestAssert.Equal(show || id == nvidia, labels.Contains("GPU system clock"));
                    var status = window.GetVisualDescendants().OfType<SectionPanel>().Single(section => Equals(section.Header, "GPU status"));
                    var expected = show ? new[] { "Core", "VRAM", "Hotspot" } : new[] { "Core", "VRAM" };
                    var headings = status.GetVisualDescendants().OfType<TextBlock>().Where(text =>
                        text is { IsEffectivelyVisible: true, Text: "Core" or "VRAM" or "Hotspot" }).ToArray();
                    TestAssert.True(headings.Select(text => text.Text).SequenceEqual(expected), $"Temperature columns on {id}");
                    var values = headings.Select(text => text.GetVisualAncestors().OfType<Grid>().First()
                        .Children.OfType<ReadingText>().Single().TranslatePoint(default, window)!.Value).ToArray();
                    for (var i = 1; i < values.Length; i++)
                    {
                        TestAssert.True(values[i].X > values[i - 1].X && Math.Abs(values[i].Y - values[0].Y) <= 1,
                            $"Temperature values on {id} should share one row with the VRAM details button visible. Positions: {string.Join(", ", values)}.");
                    }
                }
            }
        }
        finally
        {
            window.Close();
        }

        return;

        SensorSnapshot Frame(long sequence, double current, bool hotspot = false) => new(1, sequence, now,
            [
                new SensorReading(new SensorIdentity(wireView, "device", SensorComponent.GpuPin, SensorMetric.Current, 1),
                    SensorUnit.Amperes, current, now),
                new SensorReading(new SensorIdentity(nvidia, "Nvidia RTX 5090", SensorComponent.GpuCore, SensorMetric.Clock),
                    SensorUnit.Megahertz, 1650, now),
                new SensorReading(new SensorIdentity(nvidia, "Nvidia RTX 5090", SensorComponent.GpuCrossbar, SensorMetric.Clock),
                    SensorUnit.Megahertz, 1800, now),
                new SensorReading(new SensorIdentity(nvidia, "Nvidia RTX 5090", SensorComponent.GpuMemoryChip, SensorMetric.Temperature, 1),
                    SensorUnit.Celsius, 42, now),
                new SensorReading(new SensorIdentity(nvidia, "Nvidia RTX 5090", SensorComponent.GpuHotspot, SensorMetric.Temperature),
                    SensorUnit.Celsius, hotspot ? 51 : null, now),
                new SensorReading(new SensorIdentity(nvidia, "Nvidia RTX 5090", SensorComponent.GpuSystem, SensorMetric.Clock),
                    SensorUnit.Megahertz, 1500, now)
            ],
            [
                new PluginHealth(wireView, PluginState.Ready, now, null),
                new PluginHealth(nvidia, PluginState.Ready, now, null)
            ], []);
    }
}
