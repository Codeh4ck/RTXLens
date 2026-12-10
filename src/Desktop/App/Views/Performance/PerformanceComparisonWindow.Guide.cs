using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using RTXLens.App.Views.Shell;
using RTXLens.Presentation.Settings;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Performance;

internal sealed partial class PerformanceComparisonWindow
{
    internal static Window CreateComparisonGuide()
    {
        var guide = new LensWindow
        {
            Title = "Compare recordings help",
            Width = 690,
            Height = 670,
            MinWidth = 490,
            MinHeight = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var tabs = new TabControl
        {
            Theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabStripTheme")!,
            ItemsSource = new[]
            {
                GuideTab("Alignment and range",
                    GuideCard("Line up the recordings",
                        ("Ctrl+1", "Hover a chart at an event, then set it as the Baseline anchor."),
                        ("Ctrl+2", "Set the same event as the Comparison anchor. Each anchor becomes 00:00:00 for its run."),
                        ("Align", "Apply the anchor values you entered, in seconds from each recording’s original start."),
                        ("Reset alignment", "Return both anchors to the starts of their recordings.")),
                    GuideCard("Choose the analysis range",
                        ("Start and end", "Enter seconds on the aligned timeline. Negative values include time before the anchor."),
                        ("Apply", "Use the start and end values you entered."),
                        ("Visible", "Use the time currently visible in the charts."),
                        ("Overlap", "Use the common time covered by both aligned recordings."),
                        ("Named ranges", "Save an interval for this comparison window. Pick it again to restore the range and zoom to it.")),
                    GuideCard("Read the markers",
                        ("Green dotted lines", "Start and end of the selected analysis range."),
                        ("Gray dotted lines", "Start and end of the time shared by both aligned recordings."),
                        ("Orange horizontal line", "The selected frame budget on the Frame time chart."))),

                GuideTab("Recordings and charts",
                    GuideCard("Load the two runs",
                        ("Open file", "Load a completed RTX Lens recording from JSON or HTML."),
                        ("Use open recording", "Copy the completed recording from Performance Chart."),
                        ("Labels and swap", "Rename either run. Swap runs changes which run is the baseline.")),
                    GuideCard("Inspect the charts",
                        ("Metrics",
                            "Choose which readings to plot. If a metric has several sources, pair the intended device or connector from each run."),
                        ("Hover", "Read both values and their difference at the same aligned time."),
                        ("Drag or Ctrl+scroll", "Drag to pan. Hold Ctrl and scroll to zoom around the pointer."),
                        ("Fit / Zoom to range", "See both full recordings or focus on the selected interval."),
                        ("Show difference", "Plot Comparison minus Baseline on a separate scale."))),

                GuideTab("Analysis tools",
                    GuideCard("Compare the selected interval",
                        ("Summary", "See averages, peaks, energy, and FPS per watt where those metrics are available."),
                        ("Thresholds", "Compare time above or below a limit for the same metric."),
                        ("Shared data", "Shows how much of the selected interval had valid readings from both runs.")),
                    GuideCard("Inspect pins and FPS drops",
                        ("Pins", "Choose the two connectors. Bars show average pin current, and horizontal ticks show peak current."),
                        ("Peak pin spread",
                            "Shows the largest gap between the highest and lowest-current pins. It uses intervals with all six pins on both runs."),
                        ("FPS dips", "Choose a drop between measured FPS samples to see the GPU readings recorded around it or jump to its time.")),
                    GuideCard("Frame pacing",
                        ("Frame budget", "Choose an FPS target. Frames taking longer than the corresponding time are counted as slow."),
                        ("99th percentile", "The displayed-frame time at or below which 99% of measured frames fall."),
                        ("Slow frames", "Select a row and jump to its recorded timestamp with GPU telemetry on the same timeline.")))
            },
            SelectedIndex = 0
        };

        var title = new TextBlock { Text = "Compare two recordings", Classes = { "heading" } };
        var close = ActionButton("Close", "cancel-action", guide.Close);

        close.HorizontalAlignment = HorizontalAlignment.Right;

        var root = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12 };
        root.Children.Add(title);

        Grid.SetRow(tabs, 1);
        root.Children.Add(tabs);

        Grid.SetRow(close, 2);
        root.Children.Add(close);

        guide.Body = root;
        return guide;
    }

    private static TabItem GuideTab(string label, params Control[] cards)
    {
        var content = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, PageScrollbarGutter, 0) };
        foreach (var card in cards)
        {
            content.Children.Add(card);
        }

        return Tab(label, Scroll(content));
    }

    private static Control GuideCard(string title, params (string Control, string Description)[] entries)
    {
        var rows = new StackPanel();

        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var label = new TextBlock
            {
                Text = entry.Control,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };

            var description = Caption(entry.Description);
            description.FontSize = 13;

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("138,*"), ColumnSpacing = 12 };
            row.Children.Add(label);

            Grid.SetColumn(description, 1);
            row.Children.Add(description);

            rows.Children.Add(new Border
            {
                Child = row,
                Padding = new Thickness(0, 7),
                BorderThickness = index == entries.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension(DesktopBrushes.PanelBorder)
            });
        }

        var card = DashboardSection(title, null, rows);
        card.Padding = new Thickness(14, 11);

        return card;
    }
}
