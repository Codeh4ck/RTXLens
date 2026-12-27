using System.Globalization;
using RTXLens.Contracts.Enums;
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

internal sealed partial class FleetDashboardPage
{
    private Guid? _filterLink;
    private int _topic;
    private Guid? _permissionsLink;
    private (Guid Link, string Episode)? _expanded;
    private (Guid Link, string Episode)? _actions;
    private int _visibleEvents = 30;

    private void ResetFilters()
    {
        _filterLink = _permissionsLink = null;
        _topic = 0;
        _visibleEvents = 30;
        _expanded = _actions = null;
        _scroll.Offset = default;
    }

    private Control EventFilters(FleetDashboard dashboard)
    {
        var pcs = dashboard.Workstations;
        var index = Array.FindIndex(pcs, p => p.LinkId == _filterLink);

        if (index < 0)
        {
            _filterLink = null;
        }

        string[] topics = _tab switch
        {
            SectionTab.Warnings => ["All warnings", "Current", "Voltage", "Temperature", "Other"],
            SectionTab.History => ["All dates", "Today", "Yesterday", "Last 7 days"],
            _ => ["All events", "Connection", "Warning", "Protection", "Command", "Incident"]
        };

        return Flow(Filter(["All PCs", .. pcs.Select(p => p.Name)], index + 1, "Filter by PC", i =>
        {
            _filterLink = i == 0 ? null : pcs[i - 1].LinkId;
            _visibleEvents = 30;

            RenderResults();
        }), Filter(topics, _topic, topics[0], i =>
        {
            _topic = i;
            _visibleEvents = 30;

            RenderResults();
        }));
    }

    private static string Elapsed(DateTimeOffset start, DateTimeOffset end)
    {
        var time = end - start;

        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours} h" + (time.Minutes == 0 ? "" : $" {time.Minutes} min")
            : time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes} min" : $"{Math.Max(0, time.Seconds)} s";
    }

    private static string Reading(FleetEvidence evidence, double? value) => evidence.Unit switch
    {
        SensorUnit.Celsius => Format(value, "°C"),
        SensorUnit.Amperes when value.HasValue => $"{value:N2} A",
        SensorUnit.Volts when value.HasValue => $"{value:N2} V",
        SensorUnit.Percent => Format(value, "%"),
        SensorUnit.Watts => Format(value, "W"),
        _ => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—"
    };

    private static Control Values(FleetEvidence? evidence, string color) => evidence is { } e
        ? Tight(Label(Reading(e, e.Measured), 16, color), Caption($"{(e.Minimum ? "Min" : "Limit")} {Reading(e, e.Limit)}"))
        : Caption("—");

    private static string PinNames(FleetEvidence? evidence)
    {
        if (evidence is not { PinMask: > 0 } e)
        {
            return "";
        }

        return " · Pin " + string.Join(", ", Enumerable.Range(1, 6).Where(p => (e.PinMask & (1 << (p - 1))) != 0));
    }

    private static string Symbol(FleetEvidence? evidence) => evidence?.Unit switch
    {
        SensorUnit.Volts => "Voltage", SensorUnit.Amperes => "Activity", SensorUnit.Celsius => "Temperature", _ => "Warning"
    };

    private void Events(FleetDashboard dashboard, StackPanel results)
    {
        var pcs = dashboard.Workstations
            .Where(pc => !_filterLink.HasValue || pc.LinkId == _filterLink)
            .ToArray();

        if (_tab == SectionTab.Warnings)
        {
            Warnings(pcs, results);
            return;
        }

        var history = _tab == SectionTab.History;
        var timeline = new List<(DateTimeOffset Time, Func<Control> Row)>();

        foreach (var pc in pcs)
        {
            foreach (var item in pc.History)
            {
                var age = (DateTime.Today - item.StartedAt.LocalDateTime.Date).Days;
                if (history && (_topic switch { 1 => age == 0, 2 => age == 1, 3 => age is >= 0 and < 7, _ => true }))
                {
                    timeline.Add((item.StartedAt, () => IncidentRow(pc, item)));
                }
                else if (!history && item.EndedAt is { } ended)
                {
                    Add(ended, pc, "Incident", $"{item.Title} · {item.Status}", $"{SourceName(new(item.Source, "", item.Connector?.ToString()))} · {Elapsed(item.StartedAt, ended)}",
                        "Cleared", "SuccessBrush", SectionTab.History, item.Id.ToString());
                }
            }

            if (!history)
            {
                foreach (var warning in pc.Telemetry?.Warnings ?? [])
                {
                    var reading = warning.Evidence is { Measured: not null } e ? $" · {Reading(e, e.Measured)}" : "";
                    Add(warning.StartedAt, pc, "Warning", warning.Title,
                        $"{GpuName(pc, warning.GpuId)} · {SourceName(warning.Source)}{PinNames(warning.Evidence)}{reading}",
                        Symbol(warning.Evidence), "ErrorBrush", SectionTab.Warnings, warning.EpisodeId);
                }

                foreach (var change in dashboard.Activity.Where(a => a.LinkId == pc.LinkId))
                {
                    var (glyph, tone) = change.Category switch
                    {
                        "Command" => ("Command", "PrimaryBrush"), "Protection" => ("Protection", "TertiaryBrush"),
                        _ => ("Connection", "MutedTextBrush")
                    };
                    Add(change.Timestamp, pc, change.Category, change.Description, pc.Host, glyph, tone);
                }
            }
        }

        if (timeline.Count == 0)
        {
            results.Children.Add(Message(history ? "No shared incidents match this selection." : "No activity matches this selection.", "info"));
            return;
        }

        var ordered = timeline.OrderByDescending(entry => entry.Time).ToArray();
        if (history && _expanded is { } selected)
        {
            var incident = pcs.FirstOrDefault(p => p.LinkId == selected.Link)?.History.FirstOrDefault(i => i.Id.ToString() == selected.Episode);
            if (incident is not null)
            {
                _visibleEvents = Math.Max(_visibleEvents, ordered.Count(e => e.Time >= incident.StartedAt));
            }
        }

        foreach (var day in ordered.Take(_visibleEvents).GroupBy(entry => entry.Time.LocalDateTime.Date))
        {
            var title = (DateTime.Today - day.Key).Days switch { 0 => "Today", 1 => "Yesterday", _ => day.Key.ToString("D", CultureInfo.InvariantCulture) };
            var group = new StackPanel();
            var noun = history ? "incident" : "event";

            group.Children.Add(Band(IconTitle(history ? "History" : "Activity", $"{title}   ·   {day.Count()} {noun}{(day.Count() == 1 ? "" : "s")}", "MutedTextBrush", 13), 10, "InsetBrush"));

            foreach (var entry in day)
            {
                group.Children.Add(Band(entry.Row(), history ? 12 : 10));
            }

            results.Children.Add(group);
        }

        if (ordered.Length > _visibleEvents)
        {
            results.Children.Add(Choice("Show more", false, () => { _visibleEvents += 30; RenderResults(); }));
        }

        results.Children.Add(Band(Caption(history ? "Readings at trigger · Times shown on this manager" : "Manager time · Latest first")));

        return;

        void Add(DateTimeOffset at, FleetWorkstation pc, string category, string description, string note, string glyph, string color, SectionTab? target = null, string? episode = null)
        {
            if (_topic != 0 && _topic != category switch { "Connection" => 1, "Warning" => 2, "Protection" => 3, "Command" => 4, _ => 5 })
            {
                return;
            }

            timeline.Add((at, () =>
            {
                var open = IconChoice(target == SectionTab.Warnings ? "View warning" : target.HasValue ? "View incident" : "View PC", "Next", false, () =>
                {
                    if (target is not { } tab)
                    {
                        Inspect(pc.LinkId, null);
                        return;
                    }

                    ResetFilters();

                    _tab = tab;
                    _filterLink = pc.LinkId;
                    _expanded = (pc.LinkId, episode!);

                    Render();
                });

                open.MinWidth = 134;

                var marker = Surface(Marker(glyph, color), color, "InsetBrush");
                marker.Padding = new Thickness(8);
                marker.CornerRadius = new CornerRadius(16);

                var stem = new Border
                {
                    Width = 1,
                    Margin = new Thickness(0, -16),
                    [!Border.BackgroundProperty] = new DynamicResourceExtension("HudInputStrokeBrush")
                };

                var node = new Grid
                {
                    Children =
                    {
                        stem,
                        marker
                    }
                };

                return Cells("74,36,1.1*,2.5*,Auto", Caption($"{at.LocalDateTime:T}"), node,
                    Tight(Label(pc.Name), Caption(category)), Tight(Label(description, 14, color), Caption(note)), open);
            }));
        }
    }

    private Control IncidentRow(FleetWorkstation pc, FleetIncident item)
    {
        var key = (pc.LinkId, item.Id.ToString());
        var expanded = _expanded == key;
        var cards = Cards(pc);
        var index = item.GpuDeviceId is { } device ? Array.FindIndex(cards, g => g.DeviceId == device) : -1;
        var target = index < 0 ? pc.Host : $"GPU {index + 1} · {cards[index].Name}";

        var row = Cells("0.75*,1.5*,1.9*,1*,Auto,Auto",
            Tight(Label($"{item.StartedAt.LocalDateTime:t}"), Caption(item.EndedAt is { } end ? Elapsed(item.StartedAt, end) : "—")),
            Tight(Label(pc.Name), Caption(target)),
            Pair(Marker(Symbol(item.Evidence), "TertiaryBrush"), Tight(Label(item.Title),
                Caption($"{SourceName(new(item.Source, "", item.Connector?.ToString()))}{PinNames(item.Evidence)}")), "Auto,*"),
            Values(item.Evidence, "TextBrush"), Message(item.Status, item.EndedAt.HasValue ? "success" : "info", true),
            Disclosure(expanded, () =>
            {
                _expanded = expanded ? null : key;
                RenderResults();
            }));

        if (!expanded)
        {
            return row;
        }

        var connector = item.Connector is { } number ? $" · Connector {number}" : "";

        return Stack(row, Pair(Tight(Label(item.Detail ?? item.Title),
                Caption($"{item.DeviceId}{connector}   ·   {item.StartedAt.LocalDateTime:g} → {item.EndedAt?.LocalDateTime:g}")),
            Choice("View PC", false, () => Inspect(pc.LinkId, null))));
    }
}
