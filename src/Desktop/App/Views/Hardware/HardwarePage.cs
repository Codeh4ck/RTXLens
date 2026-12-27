using RTXLens.Presentation.Settings;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Avalonia.Layout;
using Avalonia.Media;
using RTXLens.App.Controls;
using RTXLens.App.ViewModels.Shell;
using RTXLens.Plugins.WireView.Contracts.Input;
using RTXLens.Presentation.Telemetry;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Hardware;

internal sealed class HardwarePage : UserControl
{
    public HardwarePage(HardwarePanelViewModel panel, ShellViewModel shell)
    {
        Margin = new Thickness(0, 0, -PageScrollbarGutter, 0);

        var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 12, PageScrollbarGutter, 12) };
        body.Children.Add(CreateHeader(panel, shell));

        if (panel.IsMsi)
        {
            body.Children.Add(AdaptiveCards(width => width >= 1100 ? 4 : 2,
                Readout("PSU TEMPERATURE", DesktopIcons.Temperature, panel.Msi.Temperature, nameof(MetricViewModel.Value), tile: true),
                Readout("PSU FAN", DesktopIcons.Fan, panel.Msi.FanSpeed, nameof(MetricViewModel.Value), tile: true),
                Readout("FAN MODE", DesktopIcons.Fan, panel.Msi.FanMode, nameof(MetricViewModel.Value), tile: true),
                Readout("REQUESTED FAN DUTY", DesktopIcons.Fan, panel.Msi.FanDuty, nameof(MetricViewModel.Value), tile: true)));

            body.Children.Add(CreateMsiDetails(panel.Msi, shell.Dashboard.GpuStatus));
        }
        else
        {
            if (panel.IsWireView)
            {
                body.Children.Add(CreateFaults(panel));
            }

            if (panel.IsAsus)
            {
                var cable = Caption();
                BindTo(cable, TextBlock.TextProperty, panel, nameof(panel.Message));
                BindTo(cable, IsVisibleProperty, panel, nameof(panel.HasCableStatus));
                body.Children.Add(cable);

                var warning = Message(tone: "error");
                BindTo(warning, ContentProperty, panel, nameof(panel.WarningText));
                BindTo(warning, IsVisibleProperty, panel, nameof(panel.HasWarning));

                body.Children.Add(warning);
            }

            body.Children.Add(CreateConnectorSummary(panel, shell.Dashboard.GpuStatus));
            body.Children.Add(CreateDetails(panel, shell));
        }

        Content = Scroll(body);
    }

    private static Grid CreateHeader(HardwarePanelViewModel panel, ShellViewModel shell)
    {
        var device = Caption();

        if (panel.IsNvidia)
        {
            BindTo(device, TextBlock.TextProperty, shell.Dashboard.GpuStatus, nameof(GpuStatusViewModel.DeviceText));
        }
        else
        {
            BindTo(device, TextBlock.TextProperty, panel, nameof(panel.DeviceText));
        }

        var iconName = panel.IsMsi ? "msi" : panel.IsWireView ? "tg" : panel.IsAsus ? "asus" : "vcore";

        var icon = new Border
        {
            Classes = { "icon-surface" },
            Child = new Image { Source = Icon(iconName), Width = 32, Height = 32 }
        };

        var title = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = panel.IsMsi ? "MSI MPG Ai1300TS / Ai1600TS" : panel.Name, Classes = { "heading" } },
                device
            }
        };

        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var devices = new ComboBox { MinWidth = 180, MaxWidth = 340 };
        Avalonia.Automation.AutomationProperties.SetName(devices, $"{panel.Name} device");

        var updating = false;

        Watch(devices, shell, UpdateDevices, nameof(shell.Associations));
        Watch(devices, panel, UpdateDevices, nameof(panel.DeviceIds));
        Watch(devices, panel, UpdateDevices, nameof(panel.DisplayedDeviceId));

        devices.SelectionChanged += (_, _) =>
        {
            if (!updating && panel.DeviceIds.ElementAtOrDefault(devices.SelectedIndex) is { } selected)
            {
                shell.Dashboard.SelectDevice(panel, selected);
            }
        };

        actions.Children.Add(devices);

        if (panel.IsMsi)
        {
            var connector = new ComboBox { ItemsSource = new[] { "Automatic", "Connector 1", "Connector 2" } };
            Avalonia.Automation.AutomationProperties.SetName(connector, "Displayed PSU connector");

            Watch(connector, panel.Msi, () => connector.SelectedIndex = panel.Msi.SelectedConnector switch { "1" => 1, "2" => 2, _ => 0 },
                nameof(panel.Msi.SelectedConnector));

            connector.SelectionChanged += (_, _) =>
            {
                var port = connector.SelectedIndex switch { 1 => "1", 2 => "2", _ => null };
                if (port != panel.Msi.SelectedConnector && panel.DisplayedDeviceId is { } id)
                {
                    shell.Dashboard.SelectDevice(panel, id, port);
                }
            };

            actions.Children.Add(connector);
        }

        if (panel.IsWireView || panel.IsMsi)
        {
            var assignment = Caption();
            var change = ActionButton("Connections", "settings-action", () =>
            {
                if (TopLevel.GetTopLevel(actions) is Shell.ShellWindow window)
                {
                    window.ShowAssociations(panel.DisplayedDeviceId, panel.IsMsi ? panel.Msi.SingleActiveConnector : null);
                }
            });

            title.Children.Add(assignment);
            actions.Children.Add(change);

            Watch(change, shell, UpdateConnection, nameof(shell.Associations));
            Watch(change, panel, UpdateConnection, nameof(panel.DisplayedDeviceId));

            void UpdateConnection()
            {
                var overview = shell.Associations;
                change.IsVisible = overview is not null;
                assignment.IsVisible = overview is not null && panel.DisplayedDeviceId is not null;

                if (overview is null || panel.DisplayedDeviceId is not { } address)
                {
                    return;
                }

                assignment.Text = panel.IsMsi
                    ? string.Join("    ", panel.Msi.Connectors.Select(connector => $"Connector {connector.Id} · {Describe(connector.Id)}"))
                    : Describe(null);

                return;

                string Describe(string? connector)
                {
                    var gpu = shell.AssociatedGpu(panel.Id, address, connector);

                    if (gpu is null)
                    {
                        var id = overview.Inventory.Devices.FirstOrDefault(d => d.PluginId == panel.Id && d.DeviceId == address)?.HardwareId;
                        var link = overview.Settings.Links.FirstOrDefault(item => item.Source.HardwareId == id && item.Source.ConnectorId == connector);

                        return link is null ? "Unassigned" : link.GpuId is null ? "Unused" : "GPU unavailable";
                    }

                    var cards = overview.Inventory.Devices
                        .Where(item => item.PluginId == Plugins.GenericNvidia.Contracts.NvidiaIdentity.Id)
                        .ToArray();

                    return cards.Length > 1 ? $"GPU {Array.IndexOf(cards, gpu) + 1} · {overview.GpuName(gpu)}" : overview.GpuName(gpu);
                }
            }
        }

        var restart = ActionButton("Restart plugin", "refresh", () => shell.RestartPluginCommand.Execute(panel.Id));
        restart.Classes.Add("desktop-action");

        BindTo(restart, IsVisibleProperty, panel, nameof(panel.CanRestart));
        BindTo(restart, IsEnabledProperty, shell, "!IsBusy");

        actions.Children.Add(restart);

        if (panel.IsMsi)
        {
            var reset = ActionButton("Reset peaks", "refresh", panel.Msi.ResetPeaks);
            reset.Classes.Add("desktop-action");

            BindTo(reset, IsVisibleProperty, panel.Msi, nameof(panel.Msi.ShowPeakHold));

            actions.Children.Add(reset);

            if (OperatingSystem.IsWindows())
            {
                var history = ActionButton("Safeguard+ History", "timer", () =>
                {
                    if (OperatingSystem.IsWindows() && TopLevel.GetTopLevel(actions) is Window owner)
                    {
                        shell.OpenSafeguardHistory(owner);
                    }
                });

                history.Classes.Add("desktop-action");

                Watch(history, shell, () => history.IsVisible = shell is { HasSafeguardHistory: true, IsSimulation: false });

                actions.Children.Add(history);
            }
        }

        if (panel.IsWireView)
        {
            var settings = ActionButton("Device settings", "settings-action", () =>
            {
                if (TopLevel.GetTopLevel(actions) is Window owner)
                {
                    var open = owner.OwnedWindows.OfType<WireViewDeviceWindow>().FirstOrDefault();
                    if (open is not null && !open.IsCurrent)
                    {
                        open.Close();
                        open = null;
                    }

                    if (open is null)
                    {
                        var window = new WireViewDeviceWindow(shell, panel);
                        shell.TrackToolWindow(window, "wireview-settings", owner, besideOwner: true);

                        window.Show(owner);
                    }
                    else
                    {
                        open.Activate();
                    }
                }
            });

            settings.Classes.Add("desktop-action");

            Watch(settings, panel, UpdateSettings);
            Watch(settings, shell, UpdateSettings, nameof(shell.CanOpenWireViewSettings));

            var identify = ActionButton("Identify", "display-action", async () =>
            {
                if (TopLevel.GetTopLevel(actions) is Window owner
                    && shell.Associations?.Inventory.Devices.FirstOrDefault(hardwareDevice =>
                        hardwareDevice.PluginId == panel.Id && hardwareDevice.DeviceId == panel.DisplayedDeviceId &&
                        hardwareDevice.HardwareId is not null) is { } identifiedDevice)
                {
                    await IdentifyDisplayWindow.OpenAsync(owner, shell, [identifiedDevice]);
                }
            });

            identify.Classes.Add("desktop-action");

            Watch(identify, shell, UpdateIdentify, nameof(shell.Associations));
            Watch(identify, panel, UpdateIdentify);

            void UpdateIdentify() => identify.IsVisible = panel.IsReporting && shell.Associations?.Inventory.Devices.Any(d =>
                d.PluginId == panel.Id && d.DeviceId == panel.DisplayedDeviceId && d.HardwareId is not null
                && d.Capabilities.Contains(Contracts.Discovery.PluginCapability.DeviceConfigurationRead)) == true;

            actions.Children.Add(identify);
            actions.Children.Add(settings);

            void UpdateSettings() => settings.IsVisible = panel is { CanReadDevice: true, IsReporting: true } && shell.CanOpenWireViewSettings;

            var clear = ActionButton("Clear faults", DesktopIcons.ChartClear, async () =>
            {
                if (TopLevel.GetTopLevel(actions) is not Window owner)
                {
                    return;
                }

                if (panel.DisplayedDeviceId is not { } target)
                {
                    return;
                }

                var api = shell.Api;
                var statusFlags = new CheckBox { Content = "Clear current fault-status flags", IsChecked = true };
                var logFlags = new CheckBox { Content = "Clear logged fault flags" };

                var content = new StackPanel
                {
                    Spacing = 8,
                    Children = { Caption("An ongoing physical fault can be reported again."), statusFlags, logFlags }
                };

                if (!await ConfirmAsync(owner, $"Clear WireView Pro II faults · {target}", content, "Clear selected flags")
                    || (statusFlags.IsChecked != true && logFlags.IsChecked != true))
                {
                    return;
                }

                if (!panel.ShowClearFaults || target != panel.DisplayedDeviceId || !ReferenceEquals(api, shell.Api))
                {
                    return;
                }

                var request = new ClearFaultsRequest
                {
                    FaultStatusMask = statusFlags.IsChecked == true ? ushort.MaxValue : (ushort)0,
                    FaultLogMask = logFlags.IsChecked == true ? ushort.MaxValue : (ushort)0
                };

                await shell.RunAsync(() => api.ClearWireViewFaultsAsync(target, request, shell.StopToken), "Faults cleared.");
            });

            clear.Classes.Add("desktop-action");

            void UpdateClear() => clear.IsVisible = panel.ShowClearFaults && (!shell.IsSimulation || shell.CanOpenWireViewSettings);

            Watch(clear, panel, UpdateClear);
            Watch(clear, shell, UpdateClear, nameof(shell.CanOpenWireViewSettings));

            actions.Children.Add(clear);
        }

        var status = Message(tone: "success", badge: true);

        BindTo(status, ContentProperty, panel, nameof(panel.State));
        BindTo(status, ToolTip.TipProperty, panel, nameof(panel.Message));

        Watch(status, panel, () =>
        {
            status.Classes.Set("success", panel.Tone == StatusTone.Positive);
            status.Classes.Set("warning", panel.Tone == StatusTone.Caution);
            status.Classes.Set("error", panel.Tone == StatusTone.Negative);
        });

        actions.Children.Add(status);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        var identity = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12,
            Children = { icon, title }
        };

        Grid.SetColumn(title, 1);
        header.Children.Add(identity);

        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);

        var breakpoint = panel.IsWireView ? 1000 : panel.IsMsi ? 960 : 720;
        header.SizeChanged += (_, _) => ArrangeHeader();

        Watch(header, panel, ArrangeHeader, nameof(panel.DeviceIds));

        return header;

        void UpdateDevices()
        {
            updating = true;
            devices.IsVisible = panel.DeviceIds.Length > 1;

            if (devices.IsVisible)
            {
                devices.ItemsSource = panel.DeviceIds.Select(DeviceLabel).ToArray();
                devices.SelectedIndex = Array.IndexOf(panel.DeviceIds, panel.DisplayedDeviceId);
            }

            updating = false;
        }

        string DeviceLabel(string id, int index)
        {
            if (shell.Device(panel.Id, id) is not null)
            {
                return shell.DeviceName(panel.Id, id);
            }

            if (panel.IsWireView)
            {
                return shell.Dashboard.FindWireViewGpu?.Invoke(id)?.Name ?? id.ToUpperInvariant();
            }

            return panel.IsMsi ? $"PSU {index + 1} · {id.Split('#').ElementAtOrDefault(2) ?? id}" : $"GPU {index + 1} · {id}";
        }

        void ArrangeHeader()
        {
            var stacked = header.Bounds.Width < breakpoint + (panel.DeviceIds.Length > 1 ? 350 : 0);
            header.ColumnSpacing = stacked ? 0 : 12;
            header.RowSpacing = stacked ? 10 : 0;

            Grid.SetRow(actions, stacked ? 1 : 0);
            Grid.SetColumn(actions, stacked ? 0 : 1);
            Grid.SetColumnSpan(actions, stacked ? 2 : 1);
        }
    }

    internal static ItemsControl CreateFaults(HardwarePanelViewModel panel) => new ItemsControl
        {
            ItemsSource = panel.Faults,
            ItemTemplate = new FuncDataTemplate<MetricViewModel>((fault, _) => new Border
            {
                Padding = new Thickness(0, 0, 0, 8), Child = Readout(fault)
            })
        };

    internal static Grid CreateConnectorSummary(HardwarePanelViewModel panel, GpuStatusViewModel gpu)
    {
        object source = panel.IsNvidia ? gpu : panel;

        var power = Readout("CONNECTOR POWER", "pin", source, nameof(panel.PowerText), tile: true);
        var fallback = Readout("BOARD POWER", "pin", gpu, nameof(gpu.PowerText), tile: true);

        BindTo(fallback, MetricDisplay.LabelProperty, gpu, nameof(gpu.PowerLabel));

        var powerTile = new Grid { Children = { power, fallback } };

        if (panel.IsNvidia)
        {
            power.IsVisible = false;
        }
        else
        {
            Watch(powerTile, panel, () =>
            {
                power.IsVisible = panel.PowerText != "Unavailable";
                fallback.IsVisible = !power.IsVisible;
            }, nameof(panel.PowerText));
        }

        var current = Readout("TOTAL CURRENT", "overcurrent", source, nameof(panel.CurrentText), tile: true);
        var voltage = Readout("VOLTAGE", "voltage", source, nameof(panel.VoltageText), tile: true);

        return panel.IsWireView
            ? AdaptiveCards(width => width >= 1160 ? 6 : width >= 650 ? 3 : 2,
                Readout(panel.CableRating, tile: true), powerTile, current, voltage,
                Readout(panel.FaultStatus, tile: true), Readout(panel.FaultLogStatus, tile: true))
            : AdaptiveCards(width => width >= 650 ? 3 : 2, powerTile, current, voltage);
    }

    private static Grid CreateDetails(HardwarePanelViewModel panel, ShellViewModel shell)
    {
        var gpu = shell.Dashboard.GpuStatus;
        var status = GpuStatusPanel.Create(gpu, panel.IsWireView ? panel : null, isDedicatedTab: panel.IsNvidia);

        if (panel.IsNvidia)
        {
            var diagnostics = Columns(status, GpuStatusPanel.CreatePower(gpu.Diagnostics), GpuStatusPanel.CreatePcie(gpu.Diagnostics));

            StackAtNarrowWidth(diagnostics, 1240);
            return diagnostics;
        }

        var pinPanel = CreateGpuPins(panel, shell.Preferences.PinMetric, shell.SetPinMetric);
        BindTo(pinPanel, IsVisibleProperty, panel, nameof(panel.HasPins));

        var details = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.55*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Children = { pinPanel, status }
        };

        details.SizeChanged += (_, _) => ArrangeDetails();
        Watch(details, panel, ArrangeDetails, nameof(panel.HasPins));

        return details;

        void ArrangeDetails()
        {
            var wide = details.Bounds.Width >= 960 && panel.HasPins;
            details.ColumnDefinitions[0].Width = new GridLength(wide ? 1.55 : 1, GridUnitType.Star);
            details.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            details.ColumnSpacing = wide ? 14 : 0;
            details.RowSpacing = wide || !panel.HasPins ? 0 : 14;

            Grid.SetRow(status, wide || !panel.HasPins ? 0 : 1);
            Grid.SetColumn(status, wide ? 1 : 0);
        }
    }

    private static Grid CreateMsiDetails(MsiPanelViewModel msi, GpuStatusViewModel gpu)
    {
        var connectors = msi.Connectors.Select(connector => CreateMsiConnector(connector)).ToArray();
        var status = GpuStatusPanel.Create(gpu, null, isDedicatedTab: false, showPower: true);

        var details = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            Children = { connectors[0], connectors[1], status }
        };

        details.SizeChanged += (_, _) => Arrange();
        Watch(details, msi, Arrange, nameof(msi.SingleActiveConnector));

        return details;

        void Arrange()
        {
            var active = msi.SingleActiveConnector;
            var wide = details.Bounds.Width >= 960 || active is null;

            connectors[0].IsVisible = active is null || active == msi.Connectors[0].Id;
            connectors[1].IsVisible = active is null || active == msi.Connectors[1].Id;

            status.IsVisible = active is not null;

            Grid.SetColumn(connectors[1], active is null ? 1 : 0);
            Grid.SetColumn(status, wide ? 1 : 0);
            Grid.SetRow(status, wide ? 0 : 1);

            details.ColumnDefinitions[0].Width = new GridLength(wide && active is not null ? 1.55 : 1, GridUnitType.Star);
            details.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            details.ColumnSpacing = wide ? 14 : 0;
            details.RowSpacing = wide ? 0 : 14;
        }
    }

    internal static SectionPanel CreateMsiConnector(MsiConnectorViewModel connector, int warningPins = 0)
    {
        var metrics = Columns(
            PinStatistic("CURRENT SPREAD (Δ)", connector, nameof(connector.Spread), 18, "TertiaryBrush", "Max − min current"),
            PinStatistic("SUM OF PIN CURRENTS", connector, nameof(connector.Total), 18));

        metrics.ColumnSpacing = 8;

        var headroom = Caption("CURRENT HEADROOM TO LIMIT");
        headroom.FontSize = 10;
        headroom.HorizontalAlignment = HorizontalAlignment.Center;

        BindTo(headroom, IsVisibleProperty, connector, nameof(connector.ShowHeadroom));

        var section = DashboardSection(connector.Name, "pin", new StackPanel { Spacing = 12, Children = { metrics, headroom, CreatePinChart(connector.Pins, warningPins) } });
        section.ContentMaxWidth = 680;

        return section;
    }

    internal static SectionPanel CreateGpuPins(HardwarePanelViewModel panel, PinMetric selected, Action<PinMetric> select, int warningPins = 0)
    {
        var metrics = Columns(
            PinStatistic("CURRENT SPREAD (Δ)", panel, nameof(panel.CurrentSpreadText), 18, "TertiaryBrush", "Max − min current"),
            PinStatistic("HIGHEST PIN", panel, nameof(panel.HighestCurrentText), 14),
            PinStatistic("LOWEST PIN", panel, nameof(panel.LowestCurrentText), 14));

        metrics.ColumnSpacing = 8;

        var headroom = Caption("CURRENT HEADROOM TO LIMIT");
        headroom.FontSize = 10;
        headroom.HorizontalAlignment = HorizontalAlignment.Center;

        BindTo(headroom, IsVisibleProperty, panel, nameof(panel.ShowHeadroom));

        var comparison = Caption();
        comparison.FontSize = 10;
        comparison.HorizontalAlignment = HorizontalAlignment.Center;

        BindTo(comparison, TextBlock.TextProperty, panel, nameof(panel.PsuComparisonLabel));
        BindTo(comparison, IsVisibleProperty, panel, nameof(panel.ShowPsuComparisonLabel));

        var reset = ActionButton("Reset peaks", "refresh", () =>
        {
            foreach (var pin in panel.Pins)
            {
                pin.ResetPeak();
            }
        });

        reset.Classes.Add("desktop-action");
        reset.HorizontalAlignment = HorizontalAlignment.Right;

        BindTo(reset, IsVisibleProperty, panel, nameof(panel.ShowPeakHold));

        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (metric, label) in new[] { (PinMetric.Current, "A"), (PinMetric.Power, "W"), (PinMetric.Voltage, "V") })
        {
            var option = new RadioButton
            {
                GroupName = "PinMetric",
                Classes = { "pin-metric" },
                Content = label,
                IsChecked = selected == metric,
                Padding = new Thickness(12, 7)
            };

            if (Application.Current?.TryFindResource("NavigationTabTheme", out var theme) == true)
            {
                option.Theme = (ControlTheme?)theme;
            }

            Avalonia.Automation.AutomationProperties.SetName(option, $"Show pin {metric.ToString().ToLowerInvariant()}");

            option.Click += (_, _) => select(metric);
            choices.Children.Add(option);
        }

        var section = DashboardSection("Pin distribution", "pin", new StackPanel
        {
            Spacing = 12,
            Children = { metrics, headroom, CreatePinChart(panel.Pins, warningPins), comparison, reset }
        });

        section.ContentMaxWidth = 680;
        section.HeaderActions = choices;

        return section;
    }

    private static Border PinStatistic(string label, object source, string path, double fontSize, string? borderBrush = null, string? detail = null)
    {
        var title = Caption(label);
        title.FontSize = 10;

        var value = new ReadingText { FontSize = fontSize, FontWeight = FontWeight.SemiBold, [!ReadingText.UnitBrushProperty] = new DynamicResourceExtension(DesktopBrushes.MutedText) };
        BindTo(value, ReadingText.ReadingProperty, source, path);

        var body = new StackPanel { Spacing = 4, Children = { title, value } };
        if (detail is not null)
        {
            var caption = Caption(detail);
            caption.FontSize = 10;
            body.Children.Add(caption);
        }

        var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8), Child = body, [!Border.BackgroundProperty] = new DynamicResourceExtension("InsetBrush") };
        if (borderBrush is not null)
        {
            card.BorderThickness = new Thickness(1);
            card[!Border.BorderBrushProperty] = new DynamicResourceExtension(borderBrush);
        }

        if (borderBrush == "TertiaryBrush")
        {
            title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(borderBrush);
            title.FontWeight = FontWeight.SemiBold;
        }

        return card;
    }

    private static Grid CreatePinChart(IReadOnlyList<PinViewModel> pins, int warningPins)
    {
        var bars = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("48,*,*,*,*,*,*"),
            ColumnSpacing = 4,
            Name = "PinDistributionPlot"
        };

        var ticks = new Canvas { Height = PinBar.PlotHeight, VerticalAlignment = VerticalAlignment.Top, Name = "PinScale" };
        bars.Children.Add(ticks);

        (PinChartScale Scale, bool Headroom)? axisState = null;

        for (var index = 0; index < pins.Count; index++)
        {
            var pin = pins[index];
            var bar = new PinBar { Label = pin.Label };

            bar.AttachedToVisualTree += (_, _) =>
            {
                Update();
                pin.PropertyChanged += OnPinChanged;
            };

            bar.DetachedFromVisualTree += (_, _) => pin.PropertyChanged -= OnPinChanged;

            Grid.SetColumn(bar, index + 1);
            bars.Children.Add(bar);

            continue;

            void Update()
            {
                bar.Reading = pin.DisplayValue;
                bar.FillFraction = pin.BarHeight / 190;
                bar.BaselineFraction = pin.Scale.Unit == "V" ? 1 - (pin.BaselineTop / 190) : null;
                bar.PeakFraction = pin.ShowPeak ? 1 - (pin.PeakTop / 190) : null;
                bar.Headroom = pin.ShowHeadroom ? pin.Headroom : null;
                bar.Comparison = pin.ShowPsuCurrent ? pin.PsuCurrentText : null;
                bar.Classes.Set("error", pin.IsWarning || (warningPins & (1 << (pin.Channel - 1))) != 0);
                bar.Classes.Set("overflow", pin.IsOverflow);
                bar.Classes.Set("headroom-warning", pin.HeadroomTone == StatusTone.Caution);
                bar.Classes.Set("headroom-error", pin.HeadroomTone == StatusTone.Negative);
            }

            void OnPinChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName is null or "" or nameof(pin.DisplayValue) or nameof(pin.PsuCurrentText) or nameof(pin.ShowPsuCurrent)
                    or nameof(pin.ShowHeadroom) or nameof(pin.PeakTop))
                {
                    Update();
                }

                if (pin == pins[0] && args.PropertyName is null or "" or nameof(pin.Scale) or nameof(pin.ShowHeadroom))
                {
                    RenderScale();
                }
            }
        }

        RenderScale();
        bars.AttachedToVisualTree += (_, _) => RenderScale();

        return bars;

        void RenderScale()
        {
            var pin = pins[0];
            var scale = pin.Scale;
            var nextState = (scale, pin.ShowHeadroom);

            if (axisState == nextState)
            {
                return;
            }

            axisState = nextState;
            ticks.Margin = new Thickness(0, PinBar.ReadingHeight + (pin.ShowHeadroom ? PinBar.HeadroomHeight : 0), 0, 0);
            ticks.Children.Clear();

            var axis = new Rectangle { Width = 1, Height = PinBar.PlotHeight, [!Shape.FillProperty] = new DynamicResourceExtension(DesktopBrushes.MutedText) };

            Canvas.SetLeft(axis, 42);
            ticks.Children.Add(axis);

            for (var index = 0; index <= scale.Intervals; index++)
            {
                var fraction = (double)index / scale.Intervals;
                var amount = scale.Maximum - (fraction * (scale.Maximum - scale.Minimum));
                var offset = fraction * PinBar.PlotHeight;

                var label = Caption(amount.ToString("0.##", CultureInfo.CurrentCulture) + scale.Unit);
                label.Width = 38;
                label.FontSize = 10;
                label.TextAlignment = TextAlignment.Right;

                Canvas.SetTop(label, offset - 7);

                var tick = new Rectangle { Width = 5, Height = 1, [!Shape.FillProperty] = new DynamicResourceExtension(DesktopBrushes.MutedText) };
                Canvas.SetLeft(tick, 42);
                Canvas.SetTop(tick, offset);

                ticks.Children.Add(label);
                ticks.Children.Add(tick);
            }
        }
    }

    internal static MetricDisplay Readout(MetricViewModel metric, bool tile = false)
    {
        var display = Readout(metric.Label, metric.IconName, metric, nameof(metric.Value), tile);
        BindTo(display, MetricDisplay.LabelProperty, metric, nameof(metric.Label));
        Watch(display, metric, () => display.Classes.Set("error", metric.Tone == StatusTone.Negative), nameof(metric.Tone));

        return display;
    }

    private static MetricDisplay Readout(string label, string? icon, object source, string path, bool tile = false)
    {
        var display = new MetricDisplay { Label = label, Icon = icon is null ? null : Icon(icon) };
        display.Classes.Set("tile", tile);

        BindTo(display, MetricDisplay.ValueProperty, source, path);
        return display;
    }
}
