using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using RTXLens.App.Controls;
using RTXLens.App.ViewModels.Shell;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Configuration.ConfigurationPage;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;
using static RTXLens.App.Views.Shell.DesktopControls;

namespace RTXLens.App.Views.Configuration;

internal sealed partial class FleetView : ProfileRequestView
{
    private readonly StackPanel _content = new() { Spacing = 12 };
    private readonly ContentControl _workstationAlert = Alert();
    private readonly ContentControl _enrollmentAlert = Alert();
    private readonly ContentControl _managerAlert = Alert();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Button _refresh;
    private readonly SectionPanel _network;
    private readonly SectionPanel _storage;
    private readonly SectionPanel _top;
    private readonly SectionPanel _join;
    private readonly StackPanel _connections = new() { Spacing = 12 };

    private FleetStatus? _status;
    private EnrollmentInvitation? _invitation;
    private Guid? _inspected;
    private bool _refreshing;
    private bool _joining;
    private bool _showDetails;

    public FleetView(ShellViewModel shell) : base(shell)
    {
        _refresh = ActionButton("Refresh", "refresh", () => RunAsync(RefreshAsync));
        _saveNetwork = CommitButton("Save settings", SaveNetworkAsync);
        _network = NetworkSettings();
        _saveRetention = CommitButton("Save retention", SaveRetentionAsync);

        _clearStorage = TrashButton("Clear storage", () =>
        {
            ReviewClear(true);
            return Task.CompletedTask;
        });

        _storage = StorageSettings();

        _code.TextChanged += (_, _) => PreviewInvitation();

        PreviewInvitation();

        _top = Section("Fleet", _connections);
        _join = EnrollmentForm();
        Content = Stack(Status, _content);

        AttachedToVisualTree += async (_, _) =>
        {
            if (!Shell.IsSimulation)
            {
                await RunAsync(RefreshAsync);
            }

            UpdateAvailability();
        };

        DetachedFromVisualTree += (_, _) => _timer.Stop();
        _timer.Tick += async (_, _) => await RefreshConnectionsAsync();

        Watch(this, Shell, UpdateAvailability, nameof(Shell.IsSimulation));
        UpdateAvailability();
    }

    private static WrapPanel Actions(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, VerticalAlignment = VerticalAlignment.Center };

        foreach (var control in controls)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(control);
        }

        return panel;
    }

    private static TextBlock Title(string text, string brush = "TextBrush", double size = 16) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension(brush)
    };

    private static Border Inset(Control child) => new()
    {
        Child = child,
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(14),
        [!Border.BackgroundProperty] = new DynamicResourceExtension("InsetBrush"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush")
    };

    private static Image Computer(bool agent, double width = 126) => new()
    {
        Source = Icon(agent ? "fleet-agent" : "fleet-manager"), Width = width, Height = width / 2, Stretch = Stretch.Uniform
    };

    private static Control RoleCard(bool agent, string heading, string description, Button action)
    {
        var accent = agent ? "TertiaryBrush" : "PrimaryBrush";

        action[!ForegroundProperty] = new DynamicResourceExtension(accent);
        action[!BorderBrushProperty] = new DynamicResourceExtension(accent);

        var body = new StackPanel
        {
            Spacing = 6, Children = { Title(agent ? "Agent" : "Manager", accent, 12), Title(heading, size: 18), Caption(description), action }
        };

        var layout = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 14 };

        Grid.SetColumn(body, 1);
        layout.Children.AddRange([Computer(agent), body]);

        return Inset(layout);
    }

    protected override void UpdateAvailability()
    {
        var ready = !IsBusy && !Shell.IsSimulation;

        _refresh.IsEnabled = ready;
        _content.IsEnabled = ready && _status is not null;

        if (Shell.IsSimulation)
        {
            Report("Exit simulation to change fleet networking.");
        }

        _timer.IsEnabled = !Shell.StopToken.IsCancellationRequested && !Shell.IsSimulation && TopLevel.GetTopLevel(this) is not null;
    }

    private async Task ConfigureAsync(IMonitoringApi api, FleetManagementOptions options)
    {
        if (Shell.Configuration.IsDirty)
        {
            throw new ArgumentException("Apply or reload your other configuration changes first.");
        }

        await api.ConfigureFleetRolesAsync(options, Shell.StopToken);

        if (!Shell.Configuration.IsDirty)
        {
            await Shell.Configuration.ReloadAsync(Shell.StopToken);
        }

        await RefreshPanelsAsync(api);
    }

    private Task SetRolesAsync(IMonitoringApi api, bool manager, bool agent)
    {
        var options = _status!.Options;
        return ConfigureAsync(api, options with { Enabled = manager || agent, ManagerEnabled = manager, AgentEnabled = agent });
    }

    private async Task RefreshAsync(IMonitoringApi api)
    {
        var status = await api.GetFleetStatusAsync(Shell.StopToken);

        LoadNetwork(status.Options, status.Name);

        _retention.Value = status.Options.RetentionDays;

        ReviewClear(false);
        Render(status);
        Report(null);
    }

    private async Task RefreshPanelsAsync(IMonitoringApi api) => Render(await api.GetFleetStatusAsync(Shell.StopToken));

    private async Task RefreshConnectionsAsync()
    {
        if (Shell.StopToken.IsCancellationRequested || TopLevel.GetTopLevel(this) is null)
        {
            _timer.Stop();
            return;
        }

        if (IsBusy || _refreshing || Shell.IsSimulation)
        {
            return;
        }

        _refreshing = true;

        try
        {
            var previous = _status;

            if (previous is null)
            {
                await RunAsync(RefreshAsync);
                return;
            }

            if (!previous.Options.Enabled)
            {
                return;
            }

            var next = await Shell.Api.GetFleetStatusAsync(Shell.StopToken);
            if (IsBusy || Shell.IsSimulation || !ReferenceEquals(previous, _status))
            {
                return;
            }

            if (previous.Options != next.Options && !NetworkDirty(previous.Options))
            {
                LoadNetwork(next.Options, next.Name);
            }

            if (!previous.Agents.SequenceEqual(next.Agents) || !SameManager(previous.Manager, next.Manager)
                || !previous.Safeguards.SequenceEqual(next.Safeguards)
                || previous.AppliedPolicy?.Applied != next.AppliedPolicy?.Applied
                || previous.Options != next.Options || previous.InvitationExpires != next.InvitationExpires
                || previous.Listening != next.Listening || previous.Issue != next.Issue)
            {
                Render(next);
            }
            else
            {
                UpdateCountdown();
            }
        }
        catch (Exception error) when (error is HttpRequestException or MonitoringApiException or IOException
            or OperationCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            Report("Fleet status unavailable. Refresh to retry.", "warning");
            _timer.Stop();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static bool SameManager(FleetPeer? left, FleetPeer? right) =>
        left is null || right is null
            ? left == right
            : left.ApprovedBindings.SequenceEqual(right.ApprovedBindings) && left == right with { ApprovedBindings = left.ApprovedBindings };

    private static void Release(Control control)
    {
        if (control.Parent is Panel panel)
        {
            panel.Children.Remove(control);
        }
    }

    private void Render(FleetStatus status)
    {
        var previous = _status;
        _status = status;

        if (previous?.Options.RetentionDays != status.Options.RetentionDays)
        {
            _retention.Value = status.Options.RetentionDays;
            RefreshRetention();
        }

        if (status.InvitationExpires != _invitation?.Expires)
        {
            _invitation = null;
        }

        if (previous?.InvitationExpires != status.InvitationExpires)
        {
            SetAlert(_workstationAlert, null);
        }

        if (previous?.Manager?.LinkId != status.Manager?.LinkId)
        {
            _showDetails = false;

            SetAlert(_managerAlert, null);
            SetAlert(_permissionsAlert, null);
            SetAlert(_enrollmentAlert, null);
        }

        if (status.Manager is not null)
        {
            _joining = false;
        }

        if (!status.Options.AgentEnabled || !status.Options.Enabled)
        {
            _code.Clear();
            _discovered.Children.Clear();

            _discovered.IsVisible = false;
            SetAlert(_enrollmentAlert, null);
        }

        var options = status.Options;
        var manager = options is { Enabled: true, ManagerEnabled: true };
        var agent = options is { Enabled: true, AgentEnabled: true };
        var active = manager || agent;

        Release(_refresh);
        Release(_managerAlert);
        Release(_permissionsAlert);
        Release(_workstationAlert);

        var header = Actions(_refresh);
        _top.HeaderActions = header;

        _content.Children.Clear();
        _connections.Children.Clear();

        var summary = Actions(Caption(status.Name + "  ·  This PC"));
        if (manager)
        {
            summary.Children.Add(Message("Manager", "info", true));
        }

        if (agent)
        {
            summary.Children.Add(Message("Agent", "info", true));
        }

        _connections.Children.Add(summary);
        if (status.Issue is { } issue)
        {
            _connections.Children.Add(Alert(issue, "warning"));
        }

        _content.Children.Add(_top);

        if (!active)
        {
            var cards = AdaptiveCards(w => w < 850 ? 1 : 2,
                RoleCard(false, "Add a PC", "Open pairing for 10 minutes to add a workstation.",
                    ActionButton("Start pairing", "display-action", StartPairingAsync)),
                RoleCard(true, "Connect to a manager", "Share readings from this PC. You control access.",
                    ActionButton("Search LAN", "refresh", SearchAsync)));

            _connections.Children.Add(cards);
            _connections.Children.Add(ActionButton("Use a private invitation", "chart-import", OpenInvitationAsync));
        }
        else
        {
            header.Children.Add(manager
                ? ActionButton("Pause manager", "cancel-action", () => RunAsync(api => SetRolesAsync(api, false, agent)))
                : ActionButton("Enable manager", "display-action", () => RunAsync(api => SetRolesAsync(api, true, agent))));

            header.Children.Add(agent
                ? ActionButton("Pause agent", "cancel-action", () => RunAsync(api => SetRolesAsync(api, manager, false)))
                : ActionButton("Connect to a manager", "display-action", OpenInvitationAsync));
        }

        if (manager && status.Listening)
        {
            _content.Children.Add(Workstations(status));
        }

        switch (agent)
        {
            case true when status.Manager is { } upstream:
                ShowManager(status, upstream);
                break;
            case true when (_joining || !manager):
                _content.Children.Add(_join);
                break;
            case true:
                _connections.Children.Add(ActionButton("Connect to a manager", "display-action", OpenInvitationAsync));
                break;
        }

        if (manager || !active)
        {
            _content.Children.Add(_network);
        }

        if (manager)
        {
            _content.Children.Add(_storage);
        }
        else
        {
            ReviewClear(false);
        }

        NetworkChanged();
    }
}
