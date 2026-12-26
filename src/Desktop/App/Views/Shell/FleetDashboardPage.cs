using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Views.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage : UserControl
{
    private enum SectionTab { Workstations, Warnings, History, Activity }

    private readonly Action _manage;
    private readonly Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> _send;
    private readonly StackPanel _body = new() { Spacing = 14, Margin = new Thickness(0, 0, 8, 8) };
    private readonly ScrollViewer _scroll;
    private readonly List<Action> _refresh = [];

    private FleetDashboard? _dashboard;
    private SectionTab _tab;
    private string? _gpu;
    private FleetSource? _source;
    private bool _permissions;

    public Guid? SelectedLink { get; private set; }

    public FleetDashboardPage(FleetDashboard? dashboard, Action manage, Func<Guid, WorkstationCommand, CancellationToken, Task<WorkstationResult>> send)
    {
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
        _dashboard = null;

        _refresh.Clear();
        _body.Children.Clear();

        _body.Children.Add(Message("Fleet service unavailable. Reconnecting…"));
    }

    private IEnumerable<object?> Layout(FleetDashboard dashboard)
    {
        yield return dashboard.Manager;

        foreach (var pc in dashboard.Workstations)
        {
            yield return (pc.LinkId, pc.Name, pc.Host, pc.Permissions, pc.Connection, pc.Telemetry is null);

            if (pc.Connection != FleetConnection.Connected)
            {
                yield return pc.LastSeen;
            }

            foreach (var warning in pc.Telemetry?.Warnings ?? [])
            {
                yield return warning;
            }

            if (SelectedLink == pc.LinkId && pc.Telemetry is { } sample)
            {
                yield return sample.Monitors is null;

                foreach (var gpu in sample.Gpus)
                {
                    yield return (gpu.Id, gpu.Name);
                }

                foreach (var device in sample.Monitors ?? [])
                {
                    yield return (device.Source, device.GpuId, device.Name);
                }
            }

            if (_tab == SectionTab.History)
            {
                foreach (var incident in pc.History)
                {
                    yield return incident;
                }
            }
        }

        if (_tab == SectionTab.Activity)
        {
            foreach (var change in dashboard.Activity)
            {
                yield return change;
            }
        }
    }

    public void Update(FleetDashboard dashboard)
    {
        var redraw = _dashboard is null || !Layout(_dashboard).SequenceEqual(Layout(dashboard));
        _dashboard = dashboard;

        if (redraw)
        {
            Render();
        }
        else
        {
            foreach (var refresh in _refresh)
            {
                refresh();
            }
        }
    }

    private FleetWorkstation Current(Guid link) => _dashboard!.Workstations.First(pc => pc.LinkId == link);

    private void Render()
    {
        _refresh.Clear();
        _body.Children.Clear();

        if (_dashboard is not { } dashboard)
        {
            return;
        }

        if (dashboard.Workstations.FirstOrDefault(workstation => workstation.LinkId == SelectedLink) is { } pc)
        {
            Workstation(pc);
            return;
        }

        SelectedLink = null;

        var count = dashboard.Workstations.Length;

        _body.Children
            .Add(Pair(Stack(Label("Fleet", 22), Caption($"{dashboard.Manager}   ·   Manager   ·   {count} paired PCs")),
                ActionButton("Manage PCs", "display-action", _manage)));

        if (count == 0)
        {
            _body.Children.Add(Message("No paired PCs. Open Manage PCs to add a workstation.", "info"));
            return;
        }

        var warnings = dashboard.Workstations
            .SelectMany(p => (p.Telemetry?.Warnings ?? []).Select(w => (Pc: p, Warning: w)))
            .OrderByDescending(item => item.Warning.StartedAt)
            .ToArray();

        var online = dashboard.Workstations.Count(p => p.Connection == FleetConnection.Connected);

        _body.Children.Add(AdaptiveCards(w => w < 700 ? 2 : 4,
            Stat("Connected PCs", () => $"{online} / {count}"),
            Stat("Reporting GPUs", () => _dashboard.Workstations.Sum(p => p.Telemetry?.Gpus.Length ?? 0).ToString()),
            Stat("GPU board power", TotalPower),
            Stat("Active warnings", () => warnings.Length.ToString(), warnings.Length == 0 ? "SuccessBrush" : "ErrorBrush")));

        if (_tab != SectionTab.Warnings && warnings.Length > 0)
        {
            _body.Children.Add(WarningBanner(warnings[0].Pc, warnings[0].Warning, warnings.Length - 1));
        }

        var tabs = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var tab in Enum.GetValues<SectionTab>())
        {
            tabs.Children.Add(Choice(tab.ToString(), _tab == tab, () => { _tab = tab; Render(); }));
        }

        _body.Children.Add(tabs);

        switch (_tab)
        {
            case SectionTab.Workstations:
                foreach (var workstation in dashboard.Workstations.OrderByDescending(row => row.Telemetry?.Warnings.Length > 0))
                {
                    _body.Children.Add(WorkstationRow(workstation));
                }

                break;
            case SectionTab.Warnings:
                foreach (var item in warnings)
                {
                    _body.Children.Add(WarningBanner(item.Pc, item.Warning));
                }

                if (warnings.Length == 0)
                {
                    _body.Children.Add(Caption("No active warnings reported."));
                }

                break;
            case SectionTab.History:
                _body.Children.Add(Caption("Latest 100 incidents per PC with history access. Offline PCs show the last synchronized records."));

                var incidents = dashboard.Workstations
                    .SelectMany(row => row.History.Select(i => (row.Name, Incident: i)))
                    .OrderByDescending(item => item.Incident.StartedAt)
                    .ToArray();

                foreach (var (name, incident) in incidents)
                {
                    _body.Children.Add(Surface(Pair(Stack(Label($"{name}   ·   {incident.Title}"),
                        Caption($"{incident.Source}   ·   {incident.StartedAt.LocalDateTime:g}   –   {incident.EndedAt?.LocalDateTime.ToString("g", CultureInfo.InvariantCulture) ?? "—"}")),
                        Label(incident.Status))));
                }

                if (incidents.Length == 0)
                {
                    _body.Children.Add(Caption("No shared incidents available."));
                }

                break;
            case SectionTab.Activity:
                foreach (var change in dashboard.Activity)
                {
                    var name = dashboard.Workstations.FirstOrDefault(item => item.LinkId == change.LinkId)?.Name;
                    _body.Children.Add(Surface(Pair(Label($"{name}   ·   {change.Description}"), Caption($"{change.Timestamp.LocalDateTime:G}"))));
                }

                if (dashboard.Activity.Length == 0)
                {
                    _body.Children.Add(Caption("No connection changes this session."));
                }

                break;
        }
    }

    private string TotalPower()
    {
        var samples = _dashboard!.Workstations
            .Where(pc => pc.Connection == FleetConnection.Connected && pc.Permissions.HasFlag(FleetPermissions.Monitor))
            .Select(pc => pc.Telemetry?.BoardPower)
            .ToArray();

        return samples.Length == 0 || samples.Any(w => !w.HasValue) ? "—" : $"{samples.Sum():N0} W";
    }

    private Control WorkstationRow(FleetWorkstation pc)
    {
        var online = pc.Connection == FleetConnection.Connected;

        var status = !online ? pc.LastSeen is { } seen ? $"Offline · {seen.LocalDateTime:g}" : pc.Connection.ToString()
            : !pc.Permissions.HasFlag(FleetPermissions.Monitor) ? "Monitoring disabled"
            : pc.Telemetry is null ? "Waiting for readings" : "Connected";

        var watts = Live(() => Format(Sample()?.BoardPower, "W"), 17, "PrimaryBrush");
        var trend = new Controls.PowerTrace(watts) { Height = 36, Width = 108, VerticalAlignment = VerticalAlignment.Center };

        BindReading(() =>
        {
            var values = Current(pc.LinkId).PowerTrend;

            trend.Seconds = values.Length;
            trend.Samples = values.Index().ToDictionary(item => item.Index, item => item.Item);

            trend.InvalidateVisual();
        });

        var identity = Pair(new Image { Source = Icon("fleet-agent"), Width = 69, Height = 40 },
            Stack(Label(pc.Name, 16), Caption(pc.Host)), "Auto,*");

        var readings = Columns(Stack(Caption("GPUs"), Live(() => Sample()?.Gpus is { Length: > 0 } cards ? cards.Length.ToString() : "—")),
            watts, trend, Stack(Caption("Peak core"), Live(() => Format(Sample()?.Gpus.Max(card => card.CoreCelsius), "°C"))));

        var connection = Pair(identity, Label(status, 13, online && pc.Telemetry is not null ? "SuccessBrush" : "MutedTextBrush"), "3*,2*");

        var count = pc.Telemetry?.Warnings.Length ?? 0;
        var row = Columns(connection, readings);

        StackAtNarrowWidth(row, 820);

        var open = Choice(count > 0 ? $"Inspect · {count}" : "View PC", count > 0,
            () => Inspect(pc.LinkId, pc.Telemetry?.Warnings.FirstOrDefault()));

        open.MinWidth = 94;
        open.HorizontalContentAlignment = HorizontalAlignment.Center;

        return Surface(Pair(row, open));

        FleetTelemetry? Sample() => Current(pc.LinkId).Telemetry;
    }

    private Control WarningBanner(FleetWorkstation pc, FleetWarning warning, int more = 0)
    {
        var gpu = Array.FindIndex(pc.Telemetry!.Gpus, g => g.Id == warning.GpuId);
        var target = gpu >= 0 ? $"   ·   GPU {gpu + 1}" : "";
        var title = Label($"{pc.Name}{target}   ·   {warning.Title}" + (more > 0 ? $"   (+{more} more)" : ""), 15, "ErrorBrush");
        var summary = Stack(title, Caption($"{SourceName(warning.Source)}   ·   {warning.Detail}   ·   Since {warning.StartedAt.LocalDateTime:t}"));

        return Surface(SelectedLink is null ? Pair(summary,
            Choice(gpu >= 0 ? "Inspect GPU" : "View PC", false, () => Inspect(pc.LinkId, warning))) : summary, "ErrorBrush", "ErrorSurfaceBrush");
    }

    private void Inspect(Guid link, FleetWarning? warning)
    {
        SelectedLink = link;

        _gpu = warning?.GpuId;
        _source = warning?.Source;

        _permissions = false;
        _scroll.Offset = default;

        Render();
    }

    internal void ShowWarnings()
    {
        SelectedLink = null;
        _tab = SectionTab.Warnings;

        Render();
    }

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

    private Control Stat(string name, Func<string> value, string tone = "TextBrush") => Surface(Stack(Caption(name), Live(value, 23, tone)));
    private static string Format(double? value, string unit) => value.HasValue ? $"{value:N0} {unit}" : "—";
}
