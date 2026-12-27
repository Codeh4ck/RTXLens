using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RTXLens.App.Views.Configuration;
using RTXLens.Client.Http;
using RTXLens.Contracts.Fleet;
using RTXLens.WarningUI;

namespace RTXLens.App.Views.Shell;

internal sealed partial class ShellWindow
{
    private readonly DispatcherTimer _fleetTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<(Guid Machine, string Episode)> _fleetNotified = [];

    private FleetDashboard? _fleetDashboard;
    internal WarningPopup? FleetWarningPopup { get; private set; }

    private bool _loadingFleet;
    private int _fleetGeneration;

    private void SetFleetAvailability(bool enabled)
    {
        FleetTab.IsVisible = enabled;
        MainNavigation.Classes.Set("compact-fleet", enabled && MainNavigation.Bounds.Width < 1260);
        _fleetGeneration++;

        if (enabled)
        {
            _fleetTimer.Start();
            RefreshFleet(null, EventArgs.Empty);

            return;
        }

        _fleetTimer.Stop();

        _fleetDashboard = null;

        _fleetNotified.Clear();
        FleetWarningPopup?.Close();

        FleetWarningBadge.IsVisible = false;

        if (_page == Page.Fleet)
        {
            Navigate(Page.Hardware, _model.Dashboard.ReportingPanels.FirstOrDefault());
        }
    }

    private void NavigationSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        MainNavigation.Classes.Set("compact-fleet", args.NewSize.Width < 1260 && FleetTab.IsVisible);

        if (FleetTab.IsChecked == true)
        {
            FleetTab.BringIntoView();
        }
    }

    private void OpenFleet(object? sender, RoutedEventArgs args)
    {
        Navigate(Page.Fleet);
        RefreshFleet(null, EventArgs.Empty);
    }

    private void ManageFleet()
    {
        Navigate(Page.Configuration);
        (PageHost.Content as ConfigurationPage)?.ShowFleet();
    }

    private async void RefreshFleet(object? sender, EventArgs args)
    {
        if (_model.StopToken.IsCancellationRequested)
        {
            _fleetTimer.Stop();
            return;
        }

        if (_loadingFleet || _closed || !_model.FleetManagerEnabled)
        {
            return;
        }

        _loadingFleet = true;

        var generation = _fleetGeneration;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_model.StopToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));

            var page = PageHost.Content as FleetDashboardPage;
            var dashboard = await _model.GetFleetDashboardAsync(page?.InspectionLink, timeout.Token, page?.InspectionGpuId);

            if (!_closed && generation == _fleetGeneration)
            {
                UpdateFleet(dashboard);
            }
        }
        catch (Exception error) when (error is HttpRequestException or MonitoringApiException or OperationCanceledException
            or ObjectDisposedException or System.Text.Json.JsonException or IOException or InvalidDataException)
        {
            if (!_closed && generation == _fleetGeneration)
            {
                _fleetDashboard = null;
                FleetWarningBadge.IsVisible = false;

                FleetWarningPopup?.Close();
                (PageHost.Content as FleetDashboardPage)?.Unavailable();
            }
        }
        finally
        {
            _loadingFleet = false;
        }
    }

    internal void UpdateFleet(FleetDashboard dashboard)
    {
        _fleetDashboard = dashboard;

        if (!FleetTab.IsVisible)
        {
            FleetTab.IsVisible = true;
            MainNavigation.Classes.Set("compact-fleet", MainNavigation.Bounds.Width < 1260);
        }

        (PageHost.Content as FleetDashboardPage)?.Update(dashboard);

        var warnings = dashboard.Workstations
            .SelectMany(pc => (pc.Telemetry?.Warnings ?? [])
            .Select(w => (Pc: pc, Warning: w)))
            .ToArray();

        FleetWarningBadge.IsVisible = warnings.Length > 0;
        FleetWarningCount.Text = warnings.Length.ToString();

        var alerts = warnings
            .Where(item => item.Warning.Notify && !item.Pc.AcknowledgedEpisodes.Contains(item.Warning.EpisodeId)
                           && item.Pc.Permissions.HasFlag(FleetPermissions.Notifications))
            .OrderByDescending(item => item.Warning.StartedAt)
            .ToArray();

        var fresh = alerts.Aggregate(false, (current, item) => current | _fleetNotified.Add((item.Pc.MachineId, item.Warning.EpisodeId)));

        _fleetNotified.RemoveWhere(key => !dashboard.Workstations.Any(pc => pc.MachineId == key.Machine &&
                                                                            (pc.Telemetry is null || pc.Telemetry.Warnings.Any(w => w.EpisodeId == key.Episode))));
        if (alerts.Length == 0 || !_model.Preferences.WarningNotifications)
        {
            FleetWarningPopup?.Close();
            return;
        }

        if (fresh && FleetWarningPopup is null)
        {
            FleetWarningPopup = new WarningPopup(() =>
            {
                RestoreWindow();

                Navigate(Page.Fleet);
                (PageHost.Content as FleetDashboardPage)?.ShowWarnings();
            });

            FleetWarningPopup.Closed += (_, _) => FleetWarningPopup = null;
        }

        if (FleetWarningPopup is { } popup)
        {
            popup.UpdateCards([
                .. alerts.Select(item =>
                {
                    var (pc, warning) = item;
                    var (source, title) = PopupWarning.Describe(warning.Title, warning.Source.PluginId);
                    var index = Array.FindIndex(pc.Telemetry!.Gpus, gpu => gpu.Id == warning.GpuId);
                    var location = index >= 0 ? $" · GPU {index + 1}" : "";

                    return PopupWarning.Create(title, $"Fleet · {pc.Name}{location} · {source}", warning.Detail);
                })
            ]);

            if (!popup.IsVisible)
            {
                popup.Show();
            }
        }
    }
}
