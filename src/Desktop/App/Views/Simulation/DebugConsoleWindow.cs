using RTXLens.Presentation.Settings;
using RTXLens.Plugins.GenericNvidia.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using RTXLens.App.Controls;
using RTXLens.App.Views.Shell;
using RTXLens.Contracts.Enums;
using RTXLens.Debugging;
using RTXLens.Debugging.ViewModels;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Simulation;

internal sealed class DebugConsoleWindow : LensWindow
{
    private static readonly string[] SourceModes = ["Live readings", "Override live readings", "Simulate device"];
    private static readonly string[] MetricModes = ["Use source", "Fixed", "Unavailable", "Stale"];
    private static readonly string[] PluginStates = Enum.GetNames<PluginState>();

    public DebugConsoleWindow(DebugSession session, Func<Task> refreshProfiles)
    {
        Title = "RTX Lens - Debug Console";
        Width = 1020;
        Height = 830;
        MinWidth = 880;
        MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var page = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };

        var tabs = CreateTabs(session, page);

        var layout = new Grid
        {
            Margin = new Thickness(18),
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            RowSpacing = 12,
            Children = { CreateSessionPanel(session, refreshProfiles), tabs, page }
        };

        Grid.SetRow(tabs, 1);
        Grid.SetRow(page, 2);

        Body = layout;
    }

    private static SectionPanel CreateSessionPanel(DebugSession session, Func<Task> refreshProfiles)
    {
        var enable = Switch("Enable telemetry simulation", session, nameof(session.Enabled));
        var reset = ActionButton("Reset all", "refresh", session.ResetAll);
        var reload = ActionButton("Reload warning profiles", "refresh", refreshProfiles);

        BindTo(reload, IsEnabledProperty, session, nameof(session.Enabled));

        var profilesStatus = Caption();

        BindTo(profilesStatus, TextBlock.TextProperty, session, nameof(session.SavedWarningProfilesStatus));
        Watch(profilesStatus, session, () => profilesStatus.IsVisible = !string.IsNullOrWhiteSpace(session.SavedWarningProfilesStatus), nameof(session.SavedWarningProfilesStatus));

        var status = Message("Simulation active", tone: "warning", badge: true);
        var safety = Caption();

        Watch(safety, session.Workstation, () =>
        {
            safety.Text = session.Workstation.Enabled
                ? "Paired phones can receive simulation alerts. Physical power commands are disabled."
                : "Simulated connector warnings can apply enabled GPU power reactions to your physical GPU.";
            ToolTip.SetTip(status, safety.Text);
        }, nameof(session.Workstation.Enabled));

        BindTo(status, IsVisibleProperty, session, nameof(session.Enabled));

        var notice = Caption();
        notice.VerticalAlignment = VerticalAlignment.Center;

        BindTo(notice, TextBlock.TextProperty, session, nameof(session.LastNotification));

        var mobile = Caption();
        BindTo(mobile, TextBlock.TextProperty, session, nameof(session.MobileStatus));
        Watch(mobile, session, () => mobile.IsVisible = !string.IsNullOrWhiteSpace(session.MobileStatus), nameof(session.MobileStatus));

        var panel = Section("Telemetry simulation", new WrapPanel
        {
            ItemSpacing = 12,
            LineSpacing = 5,
            Children = { status, profilesStatus, safety, notice, mobile }
        });

        panel.Padding = new Thickness(16, 8);

        panel.HeaderActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { enable, reload, reset }
        };

        return panel;
    }

    private static TabControl CreateTabs(DebugSession session, ContentControl page)
    {
        var tabs = new TabControl { Name = "SimulationPluginTabs" };
        if (Application.Current?.TryFindResource("ConfigurationTabStripTheme", out var tabTheme) == true)
        {
            tabs.Theme = (ControlTheme?)tabTheme;
        }

        var itemTheme = Application.Current?.TryFindResource("ConfigurationTabTheme", out var resource) == true ? resource as ControlTheme : null;

        foreach (var plugin in session.Plugins)
        {
            tabs.Items.Add(new TabItem { Header = PluginName(plugin), Theme = itemTheme });
        }

        tabs.Items.Add(new TabItem { Header = "Multi-GPU", Theme = itemTheme });
        var pages = new Control?[tabs.Items.Count];

        tabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, tabs))
            {
                SelectPlugin();
            }
        };

        tabs.SelectedIndex = 0;

        SelectPlugin();
        return tabs;

        void SelectPlugin()
        {
            var index = tabs.SelectedIndex;
            if (index >= 0)
            {
                page.Content = pages[index] ??= index == session.Plugins.Length
                    ? CreateWorkstation(session)
                    : CreatePlugin(session, session.Plugins[index]);
            }
        }
    }

    private static Control CreateWorkstation(DebugSession session)
    {
        var workstation = session.Workstation;
        var enable = Switch("Simulate multiple GPUs", workstation, nameof(workstation.Enabled));
        var setup = Section("Virtual workstation", new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Caption("Enable both simulation switches. Enable Simulate WireView on any GPU to add a meter to the WireView Pro II tab. Change polling in Configuration."),
                Switch("Add a virtual MSI PSU to Hardware associations (outputs wired to virtual GPUs 1 and 2)", workstation, nameof(workstation.IdentificationPsu)),
                new WrapPanel
                {
                    ItemSpacing = 8, LineSpacing = 8,
                    Children =
                    {
                        ActionButton("Add Astral 5090", "add-action", () => workstation.Add(true)),
                        ActionButton("Add RTX 5080", "add-action", () => workstation.Add(false)),
                        ActionButton("Reorder devices", "refresh", workstation.Reorder)
                    }
                }
            }
        });

        setup.HeaderActions = enable;

        var liveInfo = Caption("");
        var liveMeter = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var liveCard = Section("Installed GPU · Live", new StackPanel { Spacing = 10, Children = { liveInfo, liveMeter } });

        Watch(liveMeter, workstation, () => liveMeter.Content = workstation.LiveWireView is { } meter
            ? CreateWireViewEditor(meter) : null, nameof(workstation.LiveWireView));

        var selectLive = ActionButton("Use as primary", "wireview-apply", workstation.SelectLive);
        liveCard.HeaderActions = selectLive;

        Watch(liveCard, workstation, UpdateLive);
        Watch(liveCard, session, UpdateLive, nameof(session.Enabled));

        var cards = new ItemsControl
        {
            Name = "SimulatedGpuCards",
            ItemsSource = workstation.Cards,
            ItemTemplate = new FuncDataTemplate<DebugGpu>((gpu, _) => gpu is null ? null : CreateCard(gpu))
        };

        Watch(cards, workstation, UpdateCards, nameof(workstation.Enabled));
        Watch(cards, session, UpdateCards, nameof(session.Enabled));

        return Scroll(new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, PageScrollbarGutter, 0), Children = { setup, liveCard, cards } });

        void UpdateLive()
        {
            liveCard.IsVisible = workstation.Live is not null;
            liveMeter.IsEnabled = workstation.Enabled && session.Enabled;

            if (workstation.Live is { } live)
            {
                liveInfo.Text = $"{(workstation.LivePrimary ? "Primary · " : "")}{live.Name} · {live.DeviceId} · Override readings in the plugin tabs.";
                selectLive.IsEnabled = workstation.Enabled && session.Enabled && !workstation.LivePrimary;
            }
        }

        void UpdateCards() => cards.IsEnabled = workstation.Enabled && session.Enabled;

        Control CreateCard(DebugGpu gpu)
        {
            var status = Message(tone: "info", badge: true);
            status.HorizontalAlignment = HorizontalAlignment.Left;

            Watch(status, gpu, UpdateStatus);
            Watch(status, workstation, UpdateStatus, nameof(workstation.Enabled));
            Watch(status, session, UpdateStatus, nameof(session.Enabled));

            var controls = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new WrapPanel { ItemSpacing = 12, LineSpacing = 4, Children = { status, Caption($"{gpu.Device.Id}   ·   {gpu.HardwareId}") } },
                    Columns(NumberField("Board power (W)", gpu, nameof(gpu.BoardWatts), 0, 2000),
                        NumberField("GPU usage (%)", gpu, nameof(gpu.Usage), 0, 100),
                        NumberField("Core (°C)", gpu, nameof(gpu.CoreC), 0, 150),
                        NumberField("VRAM (°C)", gpu, nameof(gpu.MemoryC), 0, 150))
                }
            };

            var actions = new WrapPanel
            {
                ItemSpacing = 12, LineSpacing = 8,
                Children =
                {
                    Switch("Connected", gpu, nameof(gpu.Connected)),
                    Switch("Timeout", gpu, nameof(gpu.Timeout))
                }
            };

            if (gpu.Device.IsAstral)
            {
                actions.Children.Insert(2, Switch("Pin readings", gpu, nameof(gpu.PinsAvailable)));

                var pins = Columns([
                    .. gpu.Pins.Select(pin =>
                    {
                        var input = new NumericUpDown { Minimum = 0, Maximum = 30, Increment = 0.1m, FormatString = "0.00" };
                        BindTo(input, NumericUpDown.ValueProperty, pin, nameof(pin.Amps), BindingMode.TwoWay);

                        return Field($"Pin {pin.Number} (A)", input);
                    })
                ]);

                BindTo(pins, IsEnabledProperty, gpu, nameof(gpu.PinsAvailable));
                controls.Children.Add(pins);
            }

            controls.Children.Add(actions);
            controls.Children.Add(CreateWireViewEditor(gpu.WireView, actions));
            actions.Children.Add(ActionButton("Driver reset", "refresh", () => workstation.ResetDriver(gpu)));

            var panel = Section(gpu.Name, controls);
            panel.Margin = new Thickness(0, 0, 0, 12);

            var select = ActionButton("Use as primary", "wireview-apply", () => workstation.Select(gpu));
            Watch(select, gpu, () => select.IsEnabled = !gpu.Primary, nameof(gpu.Primary));

            panel.HeaderActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { select, ActionButton("Remove", "chart-clear", () => workstation.Remove(gpu)) }
            };

            return panel;

            void UpdateStatus()
            {
                var active = workstation.Enabled && session.Enabled;
                status.Content = active ? gpu.Status : "Waiting for simulation";
                status.Classes.Set("success", active && gpu.Healthy);
                status.Classes.Set("warning", active && !gpu.Healthy);
                status.Classes.Set("info", !active);
            }
        }
    }

    private static Control CreateWireViewEditor(DebugWireView meter, WrapPanel? actions = null)
    {
        var editor = meter.Editor;
        var toggle = Switch("Simulate WireView", editor, nameof(editor.Enabled));
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };

        Watch(body, editor, () =>
        {
            body.IsVisible = editor.Enabled;

            if (editor.Enabled && body.Content is null)
            {
                var table = CreateMetricTableLayout(editor, showLive: false);
                table.MaxHeight = 340;

                body.Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        Caption("Select Fixed to override a reading. Use source restores the simulated reading for this GPU."),
                        table
                    }
                };
            }
        }, nameof(editor.Enabled));

        if (actions is null)
        {
            return new StackPanel { Spacing = 8, Children = { toggle, body } };
        }

        actions.Children.Add(toggle);
        return body;
    }

    private static Control CreatePlugin(DebugSession session, DebugPluginViewModel plugin)
    {
        var setup = CreateSourcePanel(session, plugin);
        var metrics = CreateMetricTableLayout(plugin);

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 12,
            Children = { setup, metrics }
        };

        Grid.SetRow(metrics, 1);
        return layout;
    }

    private static Control CreateSourcePanel(DebugSession session, DebugPluginViewModel plugin)
    {
        var mode = new ComboBox { ItemsSource = SourceModes, Width = 210 };
        AutomationProperties.SetName(mode, "Reading source");
        BindTo(mode, SelectingItemsControl.SelectedIndexProperty, plugin, nameof(plugin.ModeIndex), BindingMode.TwoWay);

        var reset = IconButton("Reset plugin", "refresh", () => session.ResetPlugin(plugin.Id));

        var sourceLabel = Caption("Reading source");
        sourceLabel.VerticalAlignment = VerticalAlignment.Center;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sourceLabel, mode, reset } };
        var header = Header(PluginName(plugin));

        var state = new ComboBox { ItemsSource = PluginStates };
        BindTo(state, SelectingItemsControl.SelectedIndexProperty, plugin, nameof(plugin.StateIndex), BindingMode.TwoWay);

        var device = new TextBox { MaxLength = 128 };
        BindTo(device, TextBox.TextProperty, plugin, nameof(plugin.DeviceId), BindingMode.TwoWay);

        ToolTip.SetTip(device, "The default simulated ID can match one saved device per connector. When multiple devices have profiles on the same connector, enter the device ID from the profile you want to test.");

        var installed = Switch("Installed", plugin, nameof(plugin.Installed));
        var enabled = Switch("Enabled", plugin, nameof(plugin.Enabled));

        var switches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 36,
            Spacing = 12,
            Children = { installed, enabled }
        };

        var details = new Grid
        {
            Margin = new Thickness(16, 0, 16, 12),
            ColumnDefinitions = new ColumnDefinitions("*,*,Auto"),
            ColumnSpacing = 12,
            Children = { Field("Device ID", device), Field("Plugin state", state), switches }
        };

        Grid.SetColumn(details.Children[1], 1);
        Grid.SetColumn(switches, 2);

        BindTo(details, IsVisibleProperty, plugin, nameof(plugin.IsSimulated));

        var top = new Grid
        {
            Margin = new Thickness(16, 10),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { header, actions }
        };

        Grid.SetColumn(actions, 1);

        return new Border
        {
            Classes = { "panel-frame" },
            Child = new StackPanel { Children = { top, details } }
        };
    }

    private static Grid CreateMetricTableLayout(DebugPluginViewModel plugin, bool showLive = true)
    {
        var metrics = new ListBox
        {
            Name = "SimulationMetrics",
            Classes = { "event-rows" },
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<DebugMetricViewModel>((metric, _) => metric is null ? null : CreateMetric(metric, showLive))
        };

        AutomationProperties.SetName(metrics, "Telemetry metrics");
        ScrollViewer.SetVerticalScrollBarVisibility(metrics, ScrollBarVisibility.Auto);

        var header = new Border
        {
            Classes = { "event-header" },
            CornerRadius = new CornerRadius(7, 7, 0, 0),
            Child = showLive
                ? MetricColumns(Header("Metric"), Header("Live"), Header("Effective"), Header("Mode"), Header("Override"))
                : MetricColumns(Header("Metric"), Header("Effective"), Header("Mode"), Header("Override"))
        };

        var table = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, metrics } };
        Grid.SetRow(metrics, 1);

        var frame = new Border
        {
            Classes = { "panel-frame" },
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Child = table
        };

        Grid.SetColumn(frame, 1);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12,
            Children = { CreateCategoryTabs(plugin, metrics), frame }
        };
    }

    private static TextBlock Header(string title) => new()
    {
        Text = title,
        FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static TabControl CreateCategoryTabs(DebugPluginViewModel plugin, ListBox metrics)
    {
        var app = Application.Current!;
        var itemTheme = (ControlTheme)app.FindResource("ConfigurationTabTheme")!;

        var tabs = new TabControl
        {
            Name = "SimulationMetricCategories",
            TabStripPlacement = Dock.Left,
            Width = 145,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 4 }),
            Theme = (ControlTheme)app.FindResource("VerticalConfigurationTabStripTheme")!
        };

        AutomationProperties.SetName(tabs, "Metric categories");

        tabs.SelectionChanged += (_, args) =>
        {
            if (ReferenceEquals(args.Source, tabs) && tabs.SelectedItem is TabItem { Tag: DebugMetricViewModel[] rows })
            {
                metrics.ItemsSource = rows;
                metrics.ScrollIntoView(0);
            }
        };

        tabs.ItemsSource = plugin.Metrics.GroupBy(MetricCategory)
            .OrderByDescending(group => group.First().Definition is { Component: SensorComponent.PsuPin, Metric: SensorMetric.Current })
            .Select(group => new TabItem { Header = group.Key, Classes = { "vertical" }, Theme = itemTheme, Tag = group.ToArray() })
            .ToArray();

        tabs.SelectedIndex = 0;
        return tabs;
    }

    private static string MetricCategory(DebugMetricViewModel metric)
    {
        if (IsPinReading(metric))
        {
            var definition = metric.Definition;
            return definition.Metric switch
            {
                SensorMetric.Current when definition.Component == SensorComponent.PsuPin => $"Connector {definition.ConnectorId}",
                SensorMetric.Current => "Pin currents",
                SensorMetric.Voltage => "Pin voltages",
                SensorMetric.Power => "Pin power",
                _ => definition.Group
            };
        }

        return metric.Definition.Component == SensorComponent.PsuConnector ? "Connectors" : metric.Definition.Group;
    }

    private static Grid MetricColumns(params Control[] cells)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(cells.Length == 5 ? "*,90,90,135,190" : "*,100,135,190"),
            ColumnSpacing = 8,
            Margin = new Thickness(12, 6, 8 + PageScrollbarGutter, 6)
        };

        for (var index = 0; index < cells.Length; index++)
        {
            cells[index].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[index], index);
            row.Children.Add(cells[index]);
        }

        return row;
    }

    private static Control CreateMetric(DebugMetricViewModel metric, bool showLive)
    {
        var definition = metric.Definition;

        var label = definition.Component switch
        {
            SensorComponent.PsuPin => $"C{definition.ConnectorId} · {definition.Label}",
            SensorComponent.PsuConnector => $"Connector {definition.ConnectorId} current",
            SensorComponent.GpuPin when IsPinReading(metric) => $"P{definition.Channel} {definition.Label.ToLowerInvariant()}",
            _ => definition.Label
        };

        var mode = new ComboBox { ItemsSource = MetricModes, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(mode, $"{label} mode");
        BindTo(mode, SelectingItemsControl.SelectedIndexProperty, metric, nameof(metric.ModeIndex), BindingMode.TwoWay);

        var input = CreateOverrideInput(metric);
        AutomationProperties.SetName(input, $"{label} override");
        BindTo(input, IsEnabledProperty, metric, nameof(metric.IsValueEditable));

        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        actions.Children.Add(input);

        if (metric.Definition.IsFault)
        {
            var flags = CreateFaultMenu(metric);

            Grid.SetColumn(flags, 1);
            actions.Children.Add(flags);
        }

        var reset = IconButton($"Reset {label}", "refresh", metric.Reset);
        Grid.SetColumn(reset, 2);
        actions.Children.Add(reset);

        var name = Header(label);
        name.TextWrapping = TextWrapping.Wrap;

        var validation = Caption();
        validation[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("ErrorBrush");

        BindTo(validation, TextBlock.TextProperty, metric, nameof(metric.Error));

        validation.Bind(IsVisibleProperty, new Binding(nameof(metric.Error))
        {
            Source = metric,
            Converter = StringConverters.IsNotNullOrEmpty
        });

        var nameCell = new StackPanel { Children = { name, validation } };
        var effective = CreateReading(metric, nameof(metric.EffectiveValueText), () => metric.EffectiveValueText);

        BindTo(effective, ToolTip.TipProperty, metric, nameof(metric.EffectiveQuality));
        return showLive
            ? MetricColumns(nameCell, CreateReading(metric, nameof(metric.LiveText), () => metric.LiveText), effective, mode, actions)
            : MetricColumns(nameCell, effective, mode, actions);
    }

    private static TextBlock CreateReading(DebugMetricViewModel metric, string property, Func<string> read)
    {
        var value = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };

        BindTo(value, TextBlock.TextProperty, metric, property);
        Watch(value, metric, () => value.Classes.Set("unreported-reading", read() == DebugMetricViewModel.NotReported), property);

        return value;
    }

    private static Control CreateOverrideInput(DebugMetricViewModel metric)
    {
        if (metric.Definition.IsBoolean)
        {
            return Switch("On", metric, nameof(metric.BooleanValue));
        }

        var number = new NumericUpDown
        {
            Classes = { "curve-point" },
            Minimum = (decimal)metric.Definition.Minimum,
            Maximum = (decimal)metric.Definition.Maximum,
            Increment = metric.Definition.IsInteger ? 1 : 0.1m,
            FormatString = metric.Definition.IsInteger ? "0" : "0.###",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        BindTo(number, NumericUpDown.ValueProperty, metric, nameof(metric.Value), BindingMode.TwoWay);
        return number;
    }

    private static Button CreateFaultMenu(DebugMetricViewModel metric)
    {
        var flags = new MenuFlyout();

        var items = new (int Bit, string Label)[]
        {
            (1, "Chip overtemperature"), (2, "Sensor overtemperature"), (4, "Total overcurrent"),
            (8, "Per-pin overcurrent"), (16, "Overpower"), (32, "Current imbalance")
        };

        foreach (var (bit, label) in items)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox };

            flags.Opening += (_, _) => item.IsChecked = ((int)metric.Value & bit) != 0;
            item.Click += (_, _) => metric.Value = item.IsChecked ? (int)metric.Value | bit : (int)metric.Value & ~bit;

            flags.Items.Add(item);
        }

        var button = IconButton("Select fault bits", DesktopIcons.Info, () => { });
        button.Flyout = flags;

        BindTo(button, IsEnabledProperty, metric, nameof(metric.IsValueEditable));
        return button;
    }

    private static bool IsPinReading(DebugMetricViewModel metric) =>
        metric.Definition.Component is SensorComponent.GpuPin or SensorComponent.PsuPin
        && (metric.Definition.Metric is SensorMetric.Current or SensorMetric.Power or SensorMetric.Voltage);

    private static string PluginName(DebugPluginViewModel plugin) => plugin.Id == NvidiaIdentity.Id ? "Nvidia" : plugin.Name;

}
