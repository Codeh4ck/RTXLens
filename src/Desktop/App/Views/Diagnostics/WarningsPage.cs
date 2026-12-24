using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using RTXLens.App.ViewModels.Shell;
using RTXLens.Contracts.Warnings;
using RTXLens.Presentation.Settings;
using RTXLens.WarningUI;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Diagnostics.WarningVisuals;

namespace RTXLens.App.Views.Diagnostics;

internal sealed class WarningsPage : UserControl
{
    public WarningsPage(ShellViewModel shell, Action<string> openDevice)
    {
        var tabs = new TabControl
        {
            Margin = new Thickness(0, 12, 0, 12),
            TabStripPlacement = Dock.Left,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 4 }),
            Theme = (ControlTheme)Application.Current!.FindResource("VerticalConfigurationTabStripTheme")!
        };

        tabs.ItemsSource = new[]
        {
            Tab("Active Warnings", ActiveWarnings(shell, () => tabs.SelectedIndex = 1, openDevice)),
            Tab("History", new WarningHistoryView(shell))
        };

        tabs.SelectedIndex = 0;
        AutomationProperties.SetName(tabs, "Warnings");

        Content = tabs;
    }

    private static TabItem Tab(string header, Control content) => new()
    {
        Header = header, Content = content, Classes = { "vertical" },
        Theme = (ControlTheme)Application.Current!.FindResource("ConfigurationTabTheme")!
    };

    private static readonly string[] AllDevicesSelection = ["All devices"];

    private static Control ActiveWarnings(ShellViewModel shell, Action openHistory, Action<string> openDevice)
    {
        var dashboard = shell.Dashboard;
        var state = new ContentControl();
        var count = new ContentControl { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        (string Summary, int Total, int Active, bool AllUnavailable)? previous = null;

        Watch(state, dashboard, () =>
        {
            var current = dashboard.CurrentWarnings;
            var active = current.Count(w => w.Phase == WarningPhase.Active);
            var allUnavailable = current.All(w => w.Phase == WarningPhase.Unavailable);
            var display = (dashboard.WarningSummary, current.Count, active, allUnavailable);

            if (previous == display)
            {
                return;
            }

            previous = display;

            count.Content = current.Count == 0 ? null : Badge(active > 0 ? $"{active} active" : $"{current.Count} pending", active > 0 ? "error" : "warning");

            state.Content = dashboard.HasWarningSnapshot && current.Count == 0
                ? StatePanel("No active warnings", "Past warnings and their captured readings are available in History.", "success",
                    ActionButton("Open history", DesktopIcons.Info, openHistory))
                : current.Count == 0 || allUnavailable
                    ? StatePanel("Warning status unavailable", dashboard.WarningSummary, "warning")
                    : null;

            state.IsVisible = state.Content is not null;
        }, nameof(dashboard.WarningSummary));

        var cards = new ItemsControl
        {
            ItemsSource = dashboard.CurrentWarnings,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 10 }),
            ItemTemplate = new FuncDataTemplate<WarningState>((warning, _) => Card(warning, shell, openDevice))
        };

        var filter = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(filter, "Filter active warnings by device");

        string[] labels = [];

        filter.SelectionChanged += (_, _) => Filter();
        Watch(filter, dashboard, () =>
        {
            var devices = dashboard.CurrentWarnings.Select(item => DeviceLabel(shell, item)).Distinct().Order().ToArray();
            if (!labels.SequenceEqual(devices))
            {
                var selected = filter.SelectedItem as string;
                labels = devices;
                filter.ItemsSource = AllDevicesSelection.Concat(labels).ToArray();
                filter.SelectedIndex = Array.IndexOf(labels, selected) + 1;
                filter.IsVisible = labels.Length > 1;
            }

            Filter();
        }, nameof(dashboard.WarningSummary));

        var heading = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
            Children = { new TextBlock { Text = "Active Warnings", Classes = { "heading" }, TextWrapping = TextWrapping.Wrap }, count }
        };

        Grid.SetColumn(count, 1);
        return Scroll(new StackPanel { Spacing = 12, Children = { heading, filter, state, cards } });

        void Filter()
        {
            if (filter is { SelectedItem: string device, SelectedIndex: > 0 })
            {
                var matching = dashboard.CurrentWarnings.Where(item => DeviceLabel(shell, item) == device).ToArray();
                if (cards.ItemsSource is not WarningState[] current || !matching.SequenceEqual(current))
                {
                    cards.ItemsSource = matching;
                }
            }
            else
            {
                cards.ItemsSource = dashboard.CurrentWarnings;
            }
        }
    }

    private static string DeviceLabel(ShellViewModel shell, WarningState state)
    {
        var name = shell.DeviceName(state.PluginId, state.DeviceId);
        return state.ConnectorId is { } connector ? $"{name} · Connector {connector}" : name;
    }

    private static Control Card(WarningState state, ShellViewModel shell, Action<string> openDevice)
    {
        var warning = PopupWarning.FromState(state, shell.IsSimulation);
        var active = state.Phase == WarningPhase.Active;
        var tone = active ? "error" : "warning";
        var status = Badge(state.Phase == WarningPhase.Unavailable ? "Unable to verify" : state.Phase.ToString(), tone);
        var title = Field(warning.Source, warning.Title, 19);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12,
            Children = { Glyph(tone, 40), title, status }
        };

        Grid.SetColumn(title, 1);
        Grid.SetColumn(status, 2);

        var body = new StackPanel { Spacing = 12, Children = { header } };

        if (warning.HasReadings)
        {
            body.Children.Add(Readings(warning.Readings, active));
        }

        if (warning.Detail.Length > 0)
        {
            body.Children.Add(DialogText(warning.Detail));
        }

        if (warning.Context.Length > 0)
        {
            body.Children.Add(Caption(warning.Context));
        }

        var metadata = new WrapPanel
        {
            ItemSpacing = 20,
            LineSpacing = 8,
            Children =
            {
                Field("Started", state.StartedAt.LocalDateTime.ToString("G", CultureInfo.InvariantCulture)),
                Field("Device", DeviceLabel(shell, state))
            }
        };

        if (state.LastNotificationAt is { } notified)
        {
            metadata.Children.Add(Field("Last notification", notified.LocalDateTime.ToString("G", CultureInfo.InvariantCulture)));
        }

        if (WireViewWarningLinks.IsWireView(state))
        {
            metadata.Children.Add(WireViewWarningLinks.Link(state.DeviceId, openDevice));
        }
        else if (shell.Dashboard.ReportingPanels.Any(panel => panel.Id == state.PluginId && panel.DeviceIds.Contains(state.DeviceId)))
        {
            metadata.Children.Add(ActionButton("Open device", "settings-action", () =>
            {
                if (TopLevel.GetTopLevel(metadata) is Shell.ShellWindow window)
                {
                    window.ShowWarningDevice(state.PluginId, state.DeviceId, state.ConnectorId);
                }
            }));
        }

        if (WireViewWarningLinks.IsWireView(state) || state.PluginId == Plugins.Msi.Contracts.MsiIdentity.Id)
        {
            metadata.Children.Add(ActionButton("Review connection", "settings-action", () =>
            {
                if (TopLevel.GetTopLevel(metadata) is Shell.ShellWindow window)
                {
                    window.ShowAssociations(state.DeviceId, state.ConnectorId);
                }
            }));
        }

        body.Children.Add(metadata);

        return new Border
        {
            Padding = new Thickness(16), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(3, 1, 1, 1),
            [!Border.BackgroundProperty] = new DynamicResourceExtension(active ? "ErrorSurfaceBrush" : "WarningSurfaceBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(active ? "ErrorBrush" : "WarningBrush"), Child = body
        };
    }
}
