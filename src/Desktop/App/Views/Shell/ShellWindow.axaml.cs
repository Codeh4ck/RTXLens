using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
#if TELEMETRY_DEBUG
using Avalonia.Input;
#endif
using Avalonia.Interactivity;
using Avalonia.Threading;
using RTXLens.App.ViewModels.Shell;
using RTXLens.App.Views.Configuration;
using RTXLens.App.Views.Diagnostics;
using RTXLens.App.Views.Hardware;
using RTXLens.App.Views.Performance;
using RTXLens.App.Views.Settings;
using RTXLens.Presentation.Settings;
using RTXLens.Presentation.Telemetry;

namespace RTXLens.App.Views.Shell;

internal sealed partial class ShellWindow : LensWindow
{
    private readonly ShellViewModel _model;

    private Page _page;
    private string? _preferredPanelId;
    private string? _pendingWireView;
    private bool _selectionQueued;
    private bool _closed;
    private bool _savingPlacement;
    private bool _placementSaved;
    private Size _normalSize;
    private PixelPoint _normalPosition;

    public ShellWindow(ShellViewModel model, bool startMinimized = false, bool currentWarnings = false, string? warningDevice = null)
    {
        _model = model;
        _preferredPanelId = model.Preferences.RememberLastTab ? model.Preferences.LastTab ?? model.Preferences.StartupTabId : model.Preferences.StartupTabId;

        InitializeComponent();

        DataContext = model;

#if TELEMETRY_DEBUG
        AddHandler(KeyDownEvent, OnDebugShortcut, RoutingStrategies.Tunnel);
#endif
        Width = model.Preferences.RememberWindowSize ? model.Preferences.WindowWidth : AppPreferences.DefaultWindowWidth;
        Height = model.Preferences.RememberWindowSize ? model.Preferences.WindowHeight : AppPreferences.DefaultWindowHeight;

        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var saved = model.Preferences.WindowPlacements?.GetValueOrDefault("main");
        if (model.Preferences.RememberWindowPosition && saved is { X: { } x, Y: { } y })
        {
            var point = new PixelPoint(x, y);
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(point)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = point;
            }
        }

        Header.SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 960;
            Header.RowSpacing = compact ? 6 : 0;

            Grid.SetRow(WebsiteLinks, compact ? 1 : 0);
            Grid.SetColumn(WebsiteLinks, compact ? 0 : 1);
            Grid.SetColumnSpan(WebsiteLinks, compact ? 3 : 1);
        };

        WarningDevices.OpenDevice = ShowWireView;
        WarningDevices.Update(model.Dashboard.CurrentWarnings);

        model.Dashboard.CurrentWarnings.CollectionChanged += OnWarningsChanged;
        model.Dashboard.ReportingPanels.CollectionChanged += OnReportingPanelsChanged;
        model.PropertyChanged += OnShellChanged;

        _fleetTimer.Tick += RefreshFleet;
        SetFleetAvailability(model.FleetManagerEnabled);

        Opened += (_, _) =>
        {
            ClampWindowToScreen();
            CaptureWindowPlacement();
        };

        Opened += OnFirstOpened;
        Closing += OnClosing;
        Closed += OnClosed;

        PositionChanged += (_, _) => CaptureWindowPlacement();
        Resized += (_, _) => CaptureWindowPlacement();

        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                _model.SetVisible(IsVisible && WindowState != WindowState.Minimized);
                if (WindowState == WindowState.Minimized && _model.Preferences.MinimizeToTray && _tray?.IsAvailable == true)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (WindowState == WindowState.Minimized && !_closed)
                        {
                            HideToTray();
                        }
                    });
                }
            }
        };

        switch (_preferredPanelId)
        {
            case "warnings":
                Navigate(Page.Warnings);
                break;
            case "performance":
                Navigate(Page.Performance);
                break;
            case "event-log":
                Navigate(Page.EventLog);
                break;
            default:
                RefreshHardwarePage();
                break;
        }

        return;

        void OnFirstOpened(object? sender, EventArgs args)
        {
            Opened -= OnFirstOpened;
            InitializeWindowsIntegration(!currentWarnings && (startMinimized || model.Preferences.StartMinimized));

            if (currentWarnings)
            {
                ShowWarningTarget(warningDevice);
            }
        }
    }

#if TELEMETRY_DEBUG
    private void OnDebugShortcut(object? sender, KeyEventArgs args)
    {
        if (args is { Key: Key.F11, KeyModifiers: KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift })
        {
            _model.RevealDebugConsole();
            args.Handled = true;
        }
    }
#endif

    private void ClampWindowToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen)
        {
            return;
        }

        var area = screen.WorkingArea;
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width / screen.Scaling));
        Height = Math.Max(MinHeight, Math.Min(Height, area.Height / screen.Scaling));

        var maxX = Math.Max(area.X, area.Right - (int)Math.Ceiling(Width * screen.Scaling));
        var maxY = Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(Height * screen.Scaling));
        Position = new PixelPoint(Math.Clamp(Position.X, area.X, maxX), Math.Clamp(Position.Y, area.Y, maxY));
    }

    private void CaptureWindowPlacement()
    {
        if (WindowState == WindowState.Normal)
        {
            _normalSize = ClientSize;
            _normalPosition = Position;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_placementSaved || args.CloseReason != WindowCloseReason.WindowClosing)
        {
            return;
        }

        args.Cancel = true;
        if (_savingPlacement)
        {
            return;
        }

        if (!_exitFromTray && _model.Preferences.CloseToTray && _tray?.IsAvailable == true)
        {
            HideToTray();
            return;
        }

        _savingPlacement = true;
        try
        {
            if (!_model.Preferences.SuppressExitConfirmation)
            {
                RestoreWindow();
                if (!await ConfirmExitAsync())
                {
                    return;
                }
            }

            CaptureWindowPlacement();

            await _model.SaveMainPlacementAsync(_normalSize, _normalPosition);
            _placementSaved = true;

            Close();
        }
        finally
        {
            _savingPlacement = false;
            _exitFromTray = false;
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _closed = true;
        _fleetTimer.Stop();
        FleetWarningPopup?.Close();

        _model.Dashboard.CurrentWarnings.CollectionChanged -= OnWarningsChanged;
        _model.Dashboard.ReportingPanels.CollectionChanged -= OnReportingPanelsChanged;
        _model.PropertyChanged -= OnShellChanged;

        PageHost.Content = null;

        _model.WarningRaised -= OnWarningRaised;
        _model.Dashboard.PropertyChanged -= OnLocalWarningStateChanged;

        if (_simulationSoundLooping)
        {
            StopLocalWarningSound();
        }

        _model.WarningShutdownAvailable -= ShowWarningShutdown;

        _localPopup?.Close();
        _safeguardPopup?.Close();

        _tray?.Dispose();
        _model.Dispose();
    }

    private void OnWarningsChanged(object? sender, NotifyCollectionChangedEventArgs args) => WarningDevices.Update(_model.Dashboard.CurrentWarnings);

    private void ShowWarningTarget(string? deviceId)
    {
        if (deviceId is null || _model.IsSimulation)
        {
            ShowCurrentWarnings();
            return;
        }

        ShowWireView(deviceId);

        if (_page == Page.Warnings && !_model.Dashboard.HasWarningSnapshot)
        {
            _pendingWireView = deviceId;
        }
    }

    private void ShowWireView(string deviceId) => ShowWarningDevice(Plugins.WireView.Contracts.WireViewIdentity.Id, deviceId, null);

    internal void ShowWarningDevice(string plugin, string deviceId, string? connector)
    {
        var dashboard = _model.Dashboard;
        var panel = dashboard.ReportingPanels.FirstOrDefault(item => item.Id == plugin);
        var target = panel?.DeviceIds.FirstOrDefault(id => id.Equals(deviceId, StringComparison.OrdinalIgnoreCase));

        if (panel is null || target is null)
        {
            ShowCurrentWarnings();
            return;
        }

        _preferredPanelId = panel.Id;

        dashboard.SelectDevice(panel, target, connector);
        Navigate(Page.Hardware, panel);
    }

    private void OnReportingPanelsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_selectionQueued)
        {
            return;
        }

        _selectionQueued = true;

        Dispatcher.UIThread.Post(() =>
        {
            _selectionQueued = false;

            switch (_closed)
            {
                case false when _pendingWireView is { } device && _model.Dashboard.ReportingPanels.Any(item => item.IsWireView):
                    ShowWireView(device);
                    break;
                case false when _page == Page.Hardware:
                    RefreshHardwarePage();
                    break;
            }
        });
    }

    private void OpenHardware(object? sender, RoutedEventArgs args)
    {
        if (sender is Control { DataContext: HardwarePanelViewModel panel })
        {
            _preferredPanelId = panel.Id;
            Navigate(Page.Hardware, panel);
        }
    }

    private void OpenPerformance(object? sender, RoutedEventArgs args) => Navigate(Page.Performance);

    private void OpenEvents(object? sender, RoutedEventArgs args) => Navigate(Page.EventLog);

    private void OpenAssociations(object? sender, RoutedEventArgs args) => ShowAssociations();

    internal void ShowAssociations(string? deviceId = null, string? connector = null)
    {
        _model.DismissAssociations();

        if (PageHost.Content is not ConfigurationPage)
        {
            Navigate(Page.Configuration);
        }

        (PageHost.Content as ConfigurationPage)?.ShowAssociations(deviceId, connector);
    }

    private void DismissAssociations(object? sender, RoutedEventArgs args) => _model.DismissAssociations();

    private void OpenConfiguration(object? sender, RoutedEventArgs args) => Navigate(Page.Configuration);

    private void OpenCurrentWarnings(object? sender, RoutedEventArgs args) => ShowCurrentWarnings();

    internal void ShowCurrentWarnings() => Navigate(Page.Warnings);

    private void OpenSettings(object? sender, RoutedEventArgs args) => Navigate(Page.Settings);

    private async void OpenSupport(object? sender, RoutedEventArgs args) => await _model.RunAsync(() => Launcher.LaunchUriAsync(new Uri("https://rtxlens.com/support")));

    private async void OpenReleaseNotes(object? sender, RoutedEventArgs args)
    {
        if (sender is not HyperlinkButton link)
        {
            return;
        }

        var label = link.Content;

        link.Content = "Loading release notes…";
        link.IsEnabled = false;

        try
        {
            await ReleaseNotesWindow.ShowAsync(this, _model.StopToken);
        }
        finally
        {
            link.Content = label;
            link.IsEnabled = true;
        }
    }

    private void RefreshHardwarePage()
    {
        var dashboard = _model.Dashboard;

        var selected = dashboard.ReportingPanels.FirstOrDefault(panel => panel.Id == _preferredPanelId)
            ?? dashboard.SelectedPanel
            ?? dashboard.ReportingPanels.FirstOrDefault();

        if (PageHost.Content is null || selected != dashboard.SelectedPanel || (selected is null && PageHost.Content is HardwarePage))
        {
            Navigate(Page.Hardware, selected);
        }
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(ShellViewModel.FleetManagerEnabled):
                SetFleetAvailability(_model.FleetManagerEnabled);
                break;
            case nameof(ShellViewModel.Configuration) when _page == Page.Configuration:
                Navigate(Page.Configuration);
                break;
        }
    }

    private void Navigate(Page page, HardwarePanelViewModel? panel = null)
    {
        _pendingWireView = null;
        _page = page;

        _model.RememberTab(page switch
        {
            Page.Warnings => "warnings", Page.Performance => "performance", Page.EventLog => "event-log",
            Page.Hardware when panel?.Id == _preferredPanelId => panel?.Id,
            _ => null
        });

        _model.ShowHardware = page == Page.Hardware;
        _model.ShowConfiguration = page == Page.Configuration;
        _model.ShowPerformanceChart = page == Page.Performance;
        _model.Dashboard.SelectedPanel = panel;

        WarningsTab.IsChecked = page == Page.Warnings;
        PerformanceTab.IsChecked = page == Page.Performance;
        EventLogTab.IsChecked = page == Page.EventLog;
        FleetTab.IsChecked = page == Page.Fleet;
        if (page == Page.Fleet)
        {
            FleetTab.BringIntoView();
        }

        _model.RefreshPresentation(force: true);

        PageHost.Content = page switch
        {
            Page.Fleet => new FleetDashboardPage(_fleetDashboard, ManageFleet, _model.SendWorkstationCommandAsync, _model.HistoryApi, _model.StopToken),
            Page.Configuration => new ConfigurationPage(_model),
            Page.Warnings => new WarningsPage(_model, ShowWireView),
            Page.Settings => new SettingsPage(_model),
            Page.Performance => new PerformancePage(_model.Recorder, _model.StopPerformanceRecordingAsync),
            Page.EventLog => new EventLogPage(_model.Logs, _model.StopToken, _model.LocalEvents),
            _ when panel is not null => new HardwarePage(panel, _model),
            _ => new TextBlock
            {
                Text = "No plugins are reporting. Open Configuration to check device and plugin settings.",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            }
        };
    }

    private enum Page
    {
        Hardware,
        Warnings,
        Performance,
        EventLog,
        Fleet,
        Configuration,
        Settings
    }
}
