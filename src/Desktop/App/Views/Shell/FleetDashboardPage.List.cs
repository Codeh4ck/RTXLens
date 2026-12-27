using RTXLens.Contracts.Enums;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using RTXLens.App.Controls;
using RTXLens.App.Views.Configuration;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private static readonly string[] SortLabels = ["Workstation", "Health", "GPUs", "Board power", "Avg load", "Peak core", "Peak VRAM"];
    private static readonly string[] States = ["All states", "Warning", "Healthy", "Stale", "Offline", "Waiting", "Disabled", "Attention"];

    private const string ListWidths = "1.88*,1.05*,1.5*,1.58*,0.9*,0.96*,1.03*,14";

    private TextBox? _searchBox;
    private string _search = "";
    private int _health;
    private int _sort = 1;
    private bool _ascending = true;
    private Guid[] _rowOrder = [];

    private static string Health(FleetWorkstation pc) =>
        pc.Connection != FleetConnection.Connected ? "Offline" :
        pc.Telemetry is { Warnings.Length: > 0 } ? "Warning" :
        !pc.Permissions.HasFlag(FleetPermissions.Monitor) ? "Disabled" :
        !Monitoring(pc) ? pc.LastReading is null ? "Waiting" : "Stale" :
        Issues(pc).Any() || pc.UnconfirmedCommand is not null || pc.State?.ShutdownAt is not null ? "Attention" :
        Reporting(pc) ? "Healthy" : "Waiting";

    private static FleetGpu[] Cards(FleetWorkstation pc) => Monitoring(pc) ? pc.Telemetry!.Gpus :
        pc.Permissions.HasFlag(FleetPermissions.Monitor) ? pc.LastReading?.Gpus ?? [] : [];

    private static string AffectedGpus(FleetWorkstation pc)
    {
        var indices = Cards(pc)
            .Index()
            .Where(pair => pc.Telemetry!.Warnings.Any(w => w.GpuId == pair.Item.Id))
            .Select(pair => pair.Index + 1)
            .ToArray();

        return indices.Length == 0 ? "Unassigned source" : "GPU " + string.Join(" & ", indices);
    }

    private static ComboBox Filter(string[] options, int index, string name, Action<int> select)
    {
        var combo = new ComboBox { ItemsSource = options, SelectedIndex = index, MinWidth = 92, MaxWidth = 200, FontSize = 12, MinHeight = 34 };
        AutomationProperties.SetName(combo, name);

        combo.SelectionChanged += (_, _) =>
        {
            if (combo is { SelectedIndex: >= 0, Parent: not null })
            {
                select(combo.SelectedIndex);
            }
        };

        return combo;
    }

    private Control SearchControls()
    {
        _searchBox = new TextBox
        {
            PlaceholderText = "Search PC, IP or GPU",
            Width = 174,
            Text = _search,
            FontSize = 12,
            MinHeight = 34,
            Padding = new Thickness(30, 6, 5, 6)
        };

        _searchBox.TextChanged += (sender, _) =>
        {
            if (sender is TextBox box && box == _searchBox && _search != box.Text)
            {
                _search = box.Text ?? "";
                RenderResults();
            }
        };

        var icon = Marker("Search", "MutedTextBrush");

        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(9, 0, 0, 0);
        icon.IsHitTestVisible = false;

        return Flow(new Grid { Children = { _searchBox, icon } }, Filter(States, _health, "Filter by health", i =>
        {
            _health = i;
            RenderResults();
        }), Filter(SortLabels, _sort, "Sort by", Sort));
    }

    private void Sort(int index)
    {
        _ascending = _sort == index ? !_ascending : index < 2;
        _sort = index;

        Render();
    }

    private static double? Power(FleetGpu[] cards) =>
        cards.Length > 0 && cards.All(c => c.Watts.HasValue) ? cards.Sum(c => c.Watts) : null;

    private IEnumerable<FleetWorkstation> Ordered(FleetDashboard dashboard)
    {
        var query = _search.Trim();
        var rows = dashboard.Workstations
            .Where(pc => (_health == 0 || Health(pc) == States[_health]) &&
                         (Match(pc.Name) || Match(pc.Host) || Cards(pc).Any(c => Match(c.Name) || Match(c.Id))));

        if (_sort == 0)
        {
            return _ascending ? rows.OrderBy(pc => pc.Name, StringComparer.Ordinal) : rows.OrderByDescending(pc => pc.Name, StringComparer.Ordinal);
        }

        return rows
            .OrderBy(pc => Key(pc) is { } n ? _ascending ? n : -n : double.PositiveInfinity)
            .ThenByDescending(pc => _sort == 1 ? pc.Telemetry?.Warnings.Length : 0)
            .ThenBy(pc => pc.Name, StringComparer.Ordinal);

        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);

        double? Key(FleetWorkstation pc)
        {
            var cards = Cards(pc);

            return _sort switch
            {
                1 => Array.IndexOf(States, Health(pc)),
                2 => cards.Length,
                3 => Power(cards),
                4 => cards.Average(c => c.Usage),
                5 => cards.Max(c => c.CoreCelsius),
                _ => cards.Max(c => c.VramCelsius)
            };
        }
    }

    private static Grid Cells(string widths, params Control[] children)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new(widths),
            ColumnSpacing = 10,
            RowSpacing = 8
        };

        foreach (var (index, child) in children.Index())
        {
            Grid.SetColumn(child, index);
            child.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(child);
        }

        return grid;
    }


    private static Border Band(Control content, double vertical = 10, string? fill = null)
    {
        var band = new Border
        {
            Padding = new Thickness(14, vertical),
            BorderThickness = new Thickness(0, 1, 0, 0),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("PanelBorderBrush"),
            Child = content
        };
        if (fill is not null)
        {
            band[!Border.BackgroundProperty] = new DynamicResourceExtension(fill);
        }
        return band;
    }

    private static Control Computer(string tone)
    {
        var graphic = new Canvas { Width = 42, Height = 30, VerticalAlignment = VerticalAlignment.Center };

        Part("M1,6 H28 V23 H1 Z M14,23 V27 M8,27 H20 M31,2 H41 V27 H31 Z M33,5 H39", "MutedTextBrush");
        Part("M3,15 H9 L11,12 L14,18 L18,9 L21,15 H26 M39,11 A3,3 0 1 1 33,11 A3,3 0 1 1 39,11 M39,20 A3,3 0 1 1 33,20 A3,3 0 1 1 39,20", tone);

        return graphic;

        void Part(string path, string color)
        {
            graphic.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(path), StrokeThickness = 1.1,
                [!Shape.StrokeProperty] = new DynamicResourceExtension(color)
            });
        }
    }

    private void Workstations(FleetDashboard dashboard, StackPanel results)
    {
        var rows = Ordered(dashboard).ToArray();
        _rowOrder = [.. rows.Select(pc => pc.LinkId)];

        var header = Cells(ListWidths, [.. SortLabels.Select((title, i) =>
        {
            var arrow = _sort == i ? _ascending ? " ↑" : " ↓" : "";
            var button = Choice(title + arrow, _sort == i, () => Sort(i));

            button.Padding = new Thickness(1, 2);
            button.FontSize = 12;
            button.MinHeight = 33;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.BorderThickness = new Thickness(0);

            if (_sort == i)
            {
                button[!BackgroundProperty] = new DynamicResourceExtension("TrackBrush");
            }
            else
            {
                button.Classes.Add("column-sort");
                button[!ForegroundProperty] = new DynamicResourceExtension("MutedTextBrush");
            }

            return button;
        })]);

        var columns = Band(header, 0, "InsetBrush");
        var list = new StackPanel();

        list.Children.Add(columns);

        var views = rows.Select(WorkstationRow).ToArray();
        list.Children.AddRange(views.Select(v => v.View));

        bool? compact = null;

        list.SizeChanged += (_, args) =>
        {
            var small = args.NewSize.Width < 890;
            if (small == compact)
            {
                return;
            }

            compact = small;
            columns.IsVisible = !small;

            foreach (var view in views)
            {
                view.Layout(small);
            }
        };

        results.Children.Add(list);

        if (rows.Length == 0)
        {
            results.Children.Add(Message("No workstations match this search and health filter.", "info"));
        }

        results.Children
            .Add(Band(Pair(Caption($"{rows.Length} of {dashboard.Workstations.Length} PCs"), Caption("Stale and offline readings excluded from totals"))));
    }

    private PowerTrace Trend(Guid link, TextBlock reading, double height)
    {
        var trend = new PowerTrace(reading)
        {
            Height = height, VerticalAlignment = VerticalAlignment.Center,
            [!PowerTrace.LineBrushProperty] = new DynamicResourceExtension("PrimaryBrush")
        };

        BindReading(() =>
        {
            var values = Current(link).PowerTrend;

            trend.Seconds = values.Length;
            trend.Samples = values.Index().ToDictionary(item => item.Index, item => item.Item);

            trend.InvalidateVisual();
        });

        return trend;
    }

    private (Control View, Action<bool> Layout) WorkstationRow(FleetWorkstation pc)
    {
        var health = Health(pc);
        var warning = health == "Warning";
        var live = Monitoring(pc);
        var tone = live ? "TextBrush" : "MutedTextBrush";

        var identity = Pair(Computer(warning ? "ErrorBrush" : health is "Stale" or "Attention" ? "WarningBrush" : live ? "PrimaryBrush" : tone),
            Tight(Label(pc.Name, 13, warning ? "ErrorBrush" : tone), Caption(pc.Host)), "Auto,*");

        identity.ColumnSpacing = 9;

        var conflicts = _policyPreview.Decisions.Count(d => d.LinkId == pc.LinkId && d.Conflict);
        if (conflicts > 0 && identity.Children[1] is StackPanel details)
        {
            details.Children.Add(IconTitle("Warning", $"Policy conflicts · {conflicts}", "WarningBrush", 12));
        }

        var state = Message(warning
            ? $"{pc.Telemetry!.Warnings.Length} active"
            : health, health switch { "Warning" => "error", "Healthy" => "success", "Stale" or "Attention" => "warning", _ => "info" }, true);

        state.HorizontalAlignment = HorizontalAlignment.Left;

        var cards = Cards(pc);

        var models = cards
            .GroupBy(g => g.Name)
            .Select(group => (group.Count() > 1 ? $"{group.Count()} × " : "") + group.Key);

        var gpus = Tight(Caption(cards.Length > 0 ? string.Join(" / ", models) : "—"));

        if (warning)
        {
            gpus.Children.Add(IconTitle("Warning", AffectedGpus(pc), "ErrorBrush", 12));
        }

        var power = Live(() => Format(Power(Read()), "W"), 14, tone);
        Control watts = power;

        if (live)
        {
            watts = Cells("Auto,*", power, Trend(pc.LinkId, power, 34));
        }
        else if (pc.LastReading is { } last && cards.Length > 0)
        {
            watts = Tight(power, Live(() => Elapsed(last.ObservedAt, DateTimeOffset.Now) + " ago", 12, "MutedTextBrush"));
            ToolTip.SetTip(watts, $"Last reading · {last.ObservedAt.LocalDateTime:g}");
        }

        var bar = new ProgressBar
        {
            [!ForegroundProperty] = new DynamicResourceExtension(live ? "TertiaryBrush" : "MutedTextBrush"),
            MinWidth = 0,
            Height = 5,
            Maximum = 100,
            Margin = new Thickness(0, 3, 10, 0)
        };

        var load = Label("", 14, tone);

        BindReading(() =>
        {
            var percent = Read().Average(g => g.Usage);

            load.Text = Format(percent, "%");
            bar.IsVisible = percent.HasValue;
            bar.Value = percent ?? 0;
        });

        Control[] metrics = [watts, Tight(load, bar), Peak(false), Peak(true)];

        var labels = SortLabels.Skip(3).Select(Caption).ToArray();

        var row = Cells(ListWidths,
        [
            identity, state, gpus, .. metrics.Select((metric, i) => Tight(labels[i], metric)),
            Marker("Next", "MutedTextBrush")
        ]);

        var button = Choice(pc.Name, false, () => Inspect(pc.LinkId, null));

        AutomationProperties.SetName(button, $"View {pc.Name} · {health}");

        button.Content = row;
        button.Classes.Add("column-sort");
        button.CornerRadius = new CornerRadius(0);
        button.Padding = new Thickness(warning ? 11 : 14, 9, 14, 9);
        button.MinHeight = 65;

        var view = Band(button, 0);
        view.Padding = new Thickness(0);

        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;

        if (warning)
        {
            button.BorderThickness = new Thickness(3, 0, 0, 0);
            view.Background = new SolidColorBrush(Color.FromArgb(17, 255, 121, 151));
            button[!BorderBrushProperty] = new DynamicResourceExtension("ErrorBrush");
        }

        return (view, small =>
        {
            row.ColumnDefinitions = new(small ? "1.3*,*,*,*" : ListWidths);
            row.RowDefinitions = new(small ? "Auto,Auto" : "Auto");

            Grid.SetColumnSpan(gpus, small ? 2 : 1);

            row.Children[^1].IsVisible = !small;

            foreach (var (i, label) in labels.Index())
            {
                label.IsVisible = small;

                var cell = row.Children[i + 3];

                Grid.SetColumn(cell, small ? i : i + 3);
                Grid.SetRow(cell, small ? 1 : 0);
            }
        });

        FleetGpu[] Read() => Cards(Current(pc.LinkId));

        Control Peak(bool vram)
        {
            var value = Label("", 14, tone);
            var gpu = Caption("");
            var highlighted = false;

            BindReading(() =>
            {
                var current = Read();
                var peak = current.MaxBy(g => vram ? g.VramCelsius : g.CoreCelsius);
                var temperature = vram ? peak?.VramCelsius : peak?.CoreCelsius;

                value.Text = Format(temperature, "°C");
                gpu.IsVisible = temperature.HasValue && current.Length > 1;

                if (peak is not null)
                {
                    gpu.Text = $"GPU {Array.IndexOf(current, peak) + 1}";

                    var hot = warning && pc.Telemetry!.Warnings
                        .Any(w => w.GpuId == peak.Id && w.Evidence is { Unit: SensorUnit.Celsius } e && e.Vram == vram);

                    if (hot != highlighted)
                    {
                        highlighted = hot;
                        value[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(hot ? "ErrorBrush" : tone);
                    }
                }
            });

            return Tight(value, gpu);
        }
    }
}
