using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Views.Configuration;
using RTXLens.Client.Http;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage : UserControl
{
    private enum SectionTab
    {
        Workstations,
        Groups,
        Policies,
        Deployments,
        Warnings,
        History,
        Activity
    }

    private readonly MonitoringApiClient _api;
    private readonly CancellationToken _stopToken;
    private readonly Action _manage;
    private readonly Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> _send;
    private readonly StackPanel _body = new() { Spacing = 10, Margin = new Thickness(0, 0, 8, 8) };
    private readonly ScrollViewer _scroll;
    private readonly List<Action> _refresh = [];

    private FleetDashboard? _dashboard;
    private SectionTab _tab;
    private bool _unassigned;
    private string? _gpu;
    private FleetSource? _source;
    private bool _permissions;
    private StackPanel? _results;
    private int _summaryBindings;

    public Guid? SelectedLink { get; private set; }
    private bool Inspecting => _gpu is not null || _unassigned;
    public Guid? InspectionLink => Inspecting && _dashboard is not null && SelectedLink is { } link && Monitoring(Current(link)) ? link : null;

    public string? InspectionGpuId => InspectionLink.HasValue ? _gpu : null;

    public FleetDashboardPage(FleetDashboard? dashboard, Action manage,
        Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> send, MonitoringApiClient api, CancellationToken stopToken)
    {
        _api = api;
        _stopToken = stopToken;
        DetachedFromVisualTree += (_, _) => CancelArchiveRequest();
        _manage = manage;
        _send = send;

        Content = _scroll = Scroll(_body);

        if (dashboard is null)
        {
            _body.Children.Add(Caption("Connecting to the local Fleet service…"));
        }
        else
        {
            Update(dashboard);
        }
    }

    public void Unavailable()
    {
        CancelArchiveRequest();

        _fleet = _dashboard = null;
        _results = null;

        _refresh.Clear();
        _body.Children.Clear();

        _body.Children.Add(Message("Fleet service unavailable. Reconnecting…"));
    }

    private IEnumerable<object?> Layout(FleetDashboard dashboard)
    {
        yield return dashboard.Manager;

        foreach (var deployment in dashboard.Deployments)
        {
            yield return (deployment.Id, deployment.LinkId, deployment.Status, deployment.Updated, deployment.CanRollback);
        }

        foreach (var policy in dashboard.Policies)
        {
            yield return policy with { Settings = [] };

            foreach (var setting in policy.Settings)
            {
                yield return setting;
            }
        }

        foreach (var group in dashboard.Groups)
        {
            yield return (group.Id, group.Name);

            foreach (var id in group.Members)
            {
                yield return id;
            }
        }

        if (BrowsingArchive)
        {
            yield return (dashboard.ArchiveChanges, dashboard.RetentionDays);
        }

        foreach (var pc in dashboard.Workstations)
        {
            yield return (pc.State?.AppliedPolicy?.Applied, pc.State?.AppliedPolicy?.Drift);
            yield return (pc.LinkId, pc.Name, pc.Host, pc.Permissions, pc.Connection, pc.Telemetry is null, Health(pc));

            if (dashboard.Policies.Length > 0 || _tab == SectionTab.Policies)
            {
                foreach (var target in pc.State?.PolicyTargets ?? [])
                {
                    yield return target with { Values = [] };

                    foreach (var value in target.Values)
                    {
                        yield return value;
                    }
                }
            }

            if (pc.Telemetry is null)
            {
                yield return (pc.LastSeen, pc.LastReading?.ObservedAt, pc.StateReportedAt);
            }

            foreach (var warning in pc.Telemetry?.Warnings ?? [])
            {
                if (_tab == SectionTab.Warnings || SelectedLink == pc.LinkId)
                {
                    yield return warning;
                }
                else
                {
                    yield return (warning.EpisodeId, warning.GpuId, warning.Title,
                        warning.Source, warning.StartedAt, warning.Evidence?.Unit, warning.Evidence?.Vram, warning.Evidence?.PinMask);
                }
            }

            if ((_tab == SectionTab.Warnings && SelectedLink is null) || (SelectedLink == pc.LinkId && !Inspecting))
            {
                yield return pc.State?.ShutdownAt;
                yield return pc.UnconfirmedCommand;

                foreach (var issue in Issues(pc))
                {
                    yield return issue;
                }

                foreach (var episode in pc.AcknowledgedEpisodes)
                {
                    yield return episode;
                }

                foreach (var limit in pc.State?.HeldLimits ?? [])
                {
                    yield return limit;
                }
            }

            foreach (var card in Cards(pc))
            {
                yield return (card.Id, card.Name, card.DeviceId);
            }

            if (SelectedLink == pc.LinkId && pc.Telemetry is { } sample)
            {
                yield return (sample.HasUnassignedMonitors, sample.Monitors is null, sample.Inspection is null,
                    sample.Inspection?.GpuId, sample.Inspection?.GpuSensors.Length == 0);

                foreach (var device in sample.Monitors ?? [])
                {
                    yield return (device.Source, device.GpuId, device.Name);
                }
            }
        }
    }

    public void Update(FleetDashboard dashboard)
    {
        _fleet = dashboard;

        if (_groupId is { } id && id != Guid.Empty && dashboard.Groups.All(g => g.Id != id))
        {
            _groupId = null;

            ResetFilters();
        }

        dashboard = ScopedDashboard();

        var redraw = _dashboard is null
                     || (BrowsingArchive && !SelectedLink.HasValue && _archiveDay != DateTime.Today)
                     || !Layout(_dashboard).SequenceEqual(Layout(dashboard));

        _dashboard = dashboard;

        if (redraw)
        {
            Render();
        }
        else
        {
            if (_results is not null && SelectedLink is null && _tab == SectionTab.Workstations && _sort >= 3
                && !Ordered(dashboard).Select(pc => pc.LinkId).SequenceEqual(_rowOrder))
            {
                RenderResults();
            }

            foreach (var refresh in _refresh)
            {
                refresh();
            }
        }
    }

    private FleetWorkstation Current(Guid link) => _dashboard!.Workstations.First(pc => pc.LinkId == link);

    private void Render()
    {
        CancelArchiveRequest();
        _policyPreview = _dashboard is { Policies.Length: > 0 } snapshot
            ? FleetPolicyPreview.Evaluate(snapshot) : new([], []);

        var focusSearch = _searchBox?.IsFocused == true;
        var caret = _searchBox?.CaretIndex ?? 0;

        _searchBox = null;
        _results = null;
        _refresh.Clear();
        _body.Children.Clear();

        if (_dashboard is not { } dashboard)
        {
            return;
        }

        var selected = dashboard.Workstations.FirstOrDefault(workstation => workstation.LinkId == SelectedLink);
        if (selected is null)
        {
            SelectedLink = null;
            _gpu = null;
            _unassigned = false;
        }

        if (selected is not null && Inspecting)
        {
            Workstation(selected);
            return;
        }

        var count = dashboard.Workstations.Length;

        var controls = Flow();
        controls.HorizontalAlignment = HorizontalAlignment.Right;

        if (_tab is not (SectionTab.Groups or SectionTab.Policies or SectionTab.Deployments) && selected is null)
        {
            controls.Children.Add(GroupSelector(dashboard.Groups));
        }

        controls.Children.Add(ActionButton("Manage PCs", "display-action", _manage));

        var heading = Pair(Tight(Label("Fleet", 22), Caption($"{dashboard.Manager}   ·   Manager   ·   {Pcs(count)}")), controls);
        StackAtNarrowWidth(heading, 600, 0.65);

        _body.Children.Add(heading);

        if (_fleet!.Workstations.Length == 0 && dashboard.Groups.Length == 0)
        {
            _body.Children.Add(Message("No paired PCs. Open Manage PCs to add a workstation.", "info"));
        }

        var warnings = dashboard.Workstations
            .SelectMany(p => (p.Telemetry?.Warnings ?? []).Select(w => (Pc: p, Warning: w)))
            .OrderByDescending(item => item.Warning.StartedAt)
            .ToArray();

        var reporting = dashboard.Workstations.Count(Reporting);
        var stale = dashboard.Workstations.Count(p => Health(p) == "Stale");
        var offline = dashboard.Workstations.Count(p => p.Connection != FleetConnection.Connected);

        var affected = warnings
            .Select(w => w.Pc.LinkId)
            .Distinct()
            .Count();

        var gpuCount = warnings
            .Where(w => w.Warning.GpuId is not null)
            .Select(w => (w.Pc.LinkId, w.Warning.GpuId))
            .Distinct()
            .Count();

        _body.Children.Add(AdaptiveCards(w => w < 700 ? 2 : 4,
            Overview("Reporting PCs", $"{reporting} / {count}", $"{stale} stale · {offline} offline", "SuccessBrush"),
            Overview("Reporting GPUs", $"{dashboard.Workstations.Where(Reporting).Sum(p => p.Telemetry!.Gpus.Length)} / {dashboard.Workstations.Sum(p => Cards(p).Length)}",
                $"{Pcs(reporting)}", "TertiaryBrush"),
            Surface(Tight(IconTitle("Power", "GPU board power", "MutedTextBrush", 12, "PrimaryBrush"), Pair(Live(TotalPower, 23), Caption("Live only")))),
            Overview("Active warnings", warnings.Length.ToString(), $"{Pcs(affected)} · {Gpus(gpuCount)}",
                warnings.Length > 0 ? "ErrorBrush" : "SuccessBrush")));

        if (selected is not null)
        {
            Workstation(selected);
            return;
        }

        if (_tab == SectionTab.Workstations && warnings.Length > 0)
        {
            var targets = warnings
                .GroupBy(w => w.Pc.LinkId)
                .Take(3)
                .Select(group => $"{group.First().Pc.Name} · {AffectedGpus(group.First().Pc)}");

            var review = Choice("View warnings", false, () => NavigateTo(SectionTab.Warnings, _groupId));

            review[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");
            review.Content = Cells("Auto,Auto", Label("View warnings", 13, "ErrorBrush"), Marker("Next", "ErrorBrush"));

            AutomationProperties.SetName(review, "View warnings");

            review.Background = Brushes.Transparent;

            var scope = warnings.All(w => w.Warning.GpuId is not null) ? Gpus(gpuCount) : Pcs(affected);

            var banner = Surface(Cells("Auto,*,Auto", Marker("Warning", "ErrorBrush"),
                Tight(Label(warnings.Length == 1 ? warnings[0].Warning.Title : $"{warnings.Length} active warnings across {scope}", 14),
                    Caption(string.Join("    /    ", targets) + (affected > 3 ? $"    +{affected - 3} more" : ""))),
                review), "ErrorBrush", "ErrorSurfaceBrush");

            banner.BorderThickness = new Thickness(4, 1, 1, 1);

            _body.Children.Add(banner);
        }

        var tabs = Flow();
        tabs.ItemSpacing = 3;

        foreach (var tab in Enum.GetValues<SectionTab>())
        {
            var button = Choice(tab.ToString(), _tab == tab, () =>
            {
                NavigateTo(tab, tab is SectionTab.Groups or SectionTab.Policies or SectionTab.Deployments ? null : _groupId);
            });

            AutomationProperties.SetName(button, tab.ToString());

            var active = _tab == tab;
            var label = IconTitle(tab.ToString(), tab.ToString(), active ? "PrimaryBrush" : "TextBrush", 13);

            var countBadge = tab switch
            {
                SectionTab.Warnings => warnings.Length,
                SectionTab.Deployments => dashboard.Deployments.Count(d => d.Status is DeploymentStatus.Pending or DeploymentStatus.Sending),
                SectionTab.Policies => _policyPreview.Decisions.Count(d => d.Conflict),
                _ => 0
            };

            if (countBadge > 0)
            {
                label.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(4, 0),
                    [!Border.BackgroundProperty] = new DynamicResourceExtension("ErrorBrush"),
                    Child = Label(countBadge.ToString(), 12, "WindowBackgroundBrush")
                });
            }

            button.Content = label;
            button.Padding = new Thickness(10, 5);
            button.MinHeight = 34;
            button.BorderThickness = new Thickness(0, 0, 0, 2);

            if (active)
            {
                button[!BackgroundProperty] = new DynamicResourceExtension("TrackBrush");
            }
            else
            {
                button.Background = button.BorderBrush = Brushes.Transparent;
            }

            tabs.Children.Add(button);
        }

        Control toolbar = tabs;

        if (_tab is SectionTab.Workstations or SectionTab.Warnings)
        {
            var filters = _tab == SectionTab.Workstations ? SearchControls() : EventFilters(dashboard);
            filters.HorizontalAlignment = HorizontalAlignment.Right;

            var pair = Pair(tabs, filters);
            StackAtNarrowWidth(pair, 1140, 1.04);

            toolbar = pair;
        }

        toolbar.Margin = new Thickness(12, 10);

        _results = new StackPanel();

        var panel = Surface(BrowsingArchive ? Tight(toolbar, ArchiveFilters(dashboard), _results) : Tight(toolbar, _results));
        panel.Padding = new Thickness(0);
        panel.ClipToBounds = true;

        _body.Children.Add(panel);
        _summaryBindings = _refresh.Count;

        RenderResults();

        if (focusSearch && _searchBox is { } search)
        {
            search.Focus();
            search.CaretIndex = caret;
        }
    }

    private static string Pcs(int count) => count == 1 ? "1 PC" : $"{count} PCs";
    private static string Gpus(int count) => count == 1 ? "1 GPU" : $"{count} GPUs";

    private static bool Monitoring(FleetWorkstation pc) => pc.Connection == FleetConnection.Connected &&
        pc.Permissions.HasFlag(FleetPermissions.Monitor) && pc.Telemetry is not null;

    private static bool Reporting(FleetWorkstation pc) => Monitoring(pc) && pc.Telemetry!.Gpus.Length > 0;

    private string TotalPower() => TotalPower(_dashboard!.Workstations);

    private static string TotalPower(IEnumerable<FleetWorkstation> workstations)
    {
        double? total = null;
        foreach (var pc in workstations.Where(Reporting))
        {
            if (pc.Telemetry!.BoardPower is not { } watts)
            {
                return "—";
            }

            total = (total ?? 0) + watts;
        }

        return Format(total, "W");
    }

    private static StackPanel Tight(params Control[] controls)
    {
        var stack = Stack(controls);
        stack.Spacing = 3;

        return stack;
    }

    private static WrapPanel Flow(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        panel.Children.AddRange(controls);

        return panel;
    }

    private static Control Overview(string title, string number, string note, string tone) =>
        Surface(Tight(IconTitle(title, title, "MutedTextBrush", 12, tone),
                Pair(Label(number, 23, tone == "ErrorBrush" ? tone : "TextBrush"), Caption(note))),
            tone == "ErrorBrush" ? tone : "PanelBorderBrush", tone == "ErrorBrush" ? "ErrorSurfaceBrush" : "PanelBrush");

    private static StackPanel IconTitle(string icon, string title, string tone = "TextBrush", double size = 14, string? accent = null)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };

        line.Children.Add(Marker(icon, accent ?? tone));
        line.Children.Add(Label(title, size, tone));

        return line;
    }

    private static readonly Dictionary<string, Geometry> MarkerShapes = [];

    private static Geometry MarkerShape(string icon)
    {
        if (MarkerShapes.TryGetValue(icon, out var cached))
        {
            return cached;
        }

        var path = icon switch
        {
            "Deployments" => "M12,16 V3 M6,9 L12,3 L18,9 M3,15 V21 H21 V15",
            "Policies" => "M5,3 H19 V21 H5 Z M8,8 H16 M8,12 H16 M8,16 H13",
            "Groups" => "M2,5 H9 L12,8 H22 V20 H2 Z M2,11 H22",
            "Edit" => "M3,16 L16,3 L21,8 L8,21 H3 Z M13,6 L18,11",
            "Add" => "M2,12 H22 M12,2 V22",
            "Previous" => "M16,4 L8,12 L16,20",
            "Reporting PCs" or "Workstations" => "M2,3 H22 V17 H2 Z M12,17 V21 M7,21 H17",
            "Reporting GPUs" => "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22",
            "Power" or "Voltage" => "M14,2 L4,14 H11 L10,22 L20,9 H13 Z",
            "Down" => "M4,8 L12,16 L20,8",
            "Adjust" => "M2,7 H7 M11,7 H22 M7,5 H11 V9 H7 Z M2,17 H13 M17,17 H22 M13,15 H17 V19 H13 Z",
            "Delete" => "M3,5 H21 M8,5 V2 H16 V5 M5,5 L6,21 H18 L19,5 M10,9 V17 M14,9 V17",
            "Next" => "M8,4 L16,12 L8,20",
            "Search" => "M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L22,22",
            "History" => "M3,11 A9,9 0 1 1 5,18 M2,5 V11 H8 M12,6 V12 L16,15",
            "Activity" => "M1,12 H6 L10,3 L14,21 L18,12 H23",
            "Temperature" => "M9,14 V5 A3,3 0 0 1 15,5 V14 A5,5 0 1 1 9,14 Z M12,9 V18 M18,6 H22 M18,10 H21",
            "Protection" => "M12,2 L21,6 V12 Q20,18 12,22 Q4,18 3,12 V6 Z M8,12 L11,15 L16,9",
            "Bell" => "M3,17 H21 L19,14 V10 A7,7 0 0 0 5,10 V14 Z M10,20 Q12,23 14,20",
            "Command" => "M3,5 L10,12 L3,19 M12,19 H22",
            "Connection" => "M2,8 H21 L16,3 M22,16 H3 L8,21",
            "Cleared" => "M2,12 L9,19 L22,4",
            _ => "M12,2 L23,21 H1 Z M12,8 V14 M12,16 V18"
        };

        return MarkerShapes[icon] = Geometry.Parse(path);
    }

    private static Control Marker(string icon, string tone) => new Avalonia.Controls.Shapes.Path
    {
        Width = icon == "Next" ? 9 : 16,
        Height = icon == "Next" ? 12 : 16,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center,
        Data = MarkerShape(icon),
        StrokeThickness = 1.5,
        [!Shape.StrokeProperty] = new DynamicResourceExtension(tone)
    };

    private void RenderResults()
    {
        if (_results is null || _dashboard is not { } dashboard || SelectedLink.HasValue)
        {
            return;
        }

        _results.Children.Clear();
        _refresh.RemoveRange(_summaryBindings, _refresh.Count - _summaryBindings);

        switch (_tab)
        {
            case SectionTab.Workstations:
                Workstations(dashboard, _results);
                break;
            case SectionTab.Deployments:
                Deployments(dashboard, _results);
                break;
            case SectionTab.Policies:
                Policies(dashboard, _results);
                break;
            case SectionTab.Groups:
                Groups(dashboard, _results);
                break;
            default:
                {
                    if (BrowsingArchive)
                    {
                        LoadArchive(dashboard, _results);
                    }
                    else
                    {
                        Warnings([.. dashboard.Workstations.Where(pc => !_filterLink.HasValue || pc.LinkId == _filterLink)], _results);
                    }

                    break;
                }
        }
    }

    private static Control WarningBanner(FleetWorkstation pc, FleetWarning warning)
    {
        var gpu = Array.FindIndex(pc.Telemetry!.Gpus, g => g.Id == warning.GpuId);
        var target = gpu >= 0 ? $"   ·   GPU {gpu + 1}" : "";
        var title = Label($"{pc.Name}{target}   ·   {warning.Title}", 15, "ErrorBrush");
        var summary = Tight(title, Caption($"{SourceName(warning.Source)}   ·   {warning.Detail}   ·   Since {warning.StartedAt.LocalDateTime:t}"));

        return Surface(summary, "ErrorBrush", "ErrorSurfaceBrush");
    }

    private void Inspect(Guid link, FleetWarning? warning)
    {
        SelectedLink = link;

        _gpu = warning?.GpuId;
        _source = warning?.Source.PluginId == "generic-nvidia" ? null : warning?.Source;
        _unassigned = warning is { GpuId: null } && _source is not null;

        _permissions = false;
        _scroll.Offset = default;

        Render();
    }

    internal void ShowWarnings() => NavigateTo(SectionTab.Warnings, null);

    private static Grid Pair(Control left, Control right, string widths = "*,Auto")
    {
        var pair = new Grid { ColumnDefinitions = new(widths), ColumnSpacing = 14 };

        Grid.SetColumn(right, 1);
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;

        pair.Children.AddRange([left, right]);
        return pair;
    }

    private static TextBlock Label(string text, double size = 14, string color = "TextBrush") => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension(color)
    };

    private static Border Surface(Control content, string border = "PanelBorderBrush", string fill = "PanelBrush") => new()
    {
        Padding = new Thickness(14, 11),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension(border),
        [!Border.BackgroundProperty] = new DynamicResourceExtension(fill),
        Child = content
    };

    private static Button IconChoice(string title, string icon, bool active, Action click)
    {
        var button = Choice(title, active, click);
        AutomationProperties.SetName(button, title);

        var label = IconTitle(icon, title, active ? "PrimaryBrush" : "TextBrush", 13, "PrimaryBrush");
        if (icon == "Next")
        {
            label.Children.Move(0, 1);
        }

        button.Content = label;
        button.Padding = new Thickness(10, 5);
        button.MinHeight = 32;

        return button;
    }

    private static Button Disclosure(bool expanded, Action toggle)
    {
        var title = expanded ? "Less" : "Details";
        var button = Choice(title, false, toggle);

        AutomationProperties.SetName(button, title);

        button.Content = Marker(expanded ? "Down" : "Next", "PrimaryBrush");
        button.Classes.Add("column-sort");
        button.Padding = new Thickness(4);

        ToolTip.SetTip(button, title);
        return button;
    }

    private static Button Choice(string text, bool active, Action click)
    {
        var button = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };

        if (active)
        {
            button[!ForegroundProperty] = new DynamicResourceExtension("PrimaryBrush");
            button[!BorderBrushProperty] = new DynamicResourceExtension("PrimaryBrush");
            button.FontWeight = FontWeight.Bold;
        }

        button.Click += (_, _) => click();
        return button;
    }

    private void BindReading(Action update)
    {
        _refresh.Add(update);
        update();
    }

    private TextBlock Live(Func<string> read, double size = 15, string color = "TextBrush")
    {
        var text = Label("", size, color);
        BindReading(() => text.Text = read());

        return text;
    }


    private static string Format(double? value, string unit) => value.HasValue ? $"{value:N0} {unit}" : "—";
}
