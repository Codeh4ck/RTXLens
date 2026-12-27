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
    private bool BrowsingArchive => _tab is SectionTab.History or SectionTab.Activity;

    private void ResetFilters()
    {
        _filterLink = _permissionsLink = null;
        _topic = 0;

        ResetArchive();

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

        return Flow(Filter(["All PCs", .. pcs.Select(p => p.Name)], index + 1, "Filter by PC", i =>
        {
            _filterLink = i == 0 ? null : pcs[i - 1].LinkId;
            RenderResults();
        }), Filter(["All warnings", "Current", "Voltage", "Temperature", "Other"], _topic, "All warnings", i =>
        {
            _topic = i;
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
        SensorUnit.Volts => "Voltage",
        SensorUnit.Amperes => "Activity",
        SensorUnit.Celsius => "Temperature",
        _ => "Warning"
    };

    private void ArchiveRows(FleetArchivePage page, StackPanel results)
    {
        var history = _tab == SectionTab.History;

        foreach (var day in page.Items.GroupBy(entry => entry.Cursor.Time.LocalDateTime.Date))
        {
            var title = (DateTime.Today - day.Key).Days switch { 0 => "Today", 1 => "Yesterday", _ => day.Key.ToString("D", CultureInfo.InvariantCulture) };
            var noun = history ? "incident" : "event";

            results.Children.Add(Band(IconTitle(history ? "History" : "Activity", $"{title}   ·   {day.Count()} {noun}{(day.Count() == 1 ? "" : "s")}", "MutedTextBrush", 13), 10, "InsetBrush"));

            foreach (var entry in day)
            {
                var pc = Current(entry.LinkId);

                if (entry.Incident is { } item)
                {
                    if (history)
                    {
                        results.Children.Add(Band(IncidentRow(pc, item), 12));
                    }
                    else if (item.EndedAt is { } ended)
                    {
                        Add(ended, pc, "Incident", $"{item.Title} · {item.Status}",
                            $"{SourceName(new(item.Source, "", item.Connector?.ToString()))} · {Elapsed(item.StartedAt, ended)}",
                            "Cleared", "SuccessBrush", SectionTab.History, item.Id.ToString());
                    }
                }
                else if (entry.Warning is { } warning)
                {
                    var reading = warning.Evidence is { Measured: not null } e ? $" · {Reading(e, e.Measured)}" : "";
                    Add(warning.StartedAt, pc, "Warning", warning.Title,
                        $"{GpuName(pc, warning.GpuId)} · {SourceName(warning.Source)}{PinNames(warning.Evidence)}{reading}",
                        Symbol(warning.Evidence), "ErrorBrush", SectionTab.Warnings, warning.EpisodeId);
                }
                else if (entry.Activity is { Command: { } trace } command)
                {
                    results.Children.Add(CommandRow(pc, command, trace));
                }
                else if (entry.Activity is { } change)
                {
                    var (glyph, tone) = change.Category switch
                    {
                        "Acknowledgment" => ("Cleared", "SuccessBrush"),
                        "Command" => ("Command", "PrimaryBrush"), "Protection" => ("Protection", "TertiaryBrush"),
                        _ => ("Connection", "MutedTextBrush")
                    };
                    Add(change.Timestamp, pc, change.Category, change.Description, pc.Host, glyph, tone);
                }
            }
        }

        return;

        void Add(DateTimeOffset at, FleetWorkstation pc, string category, string description, string note, string glyph, string color, SectionTab? target = null, string? episode = null)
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

                if (tab == SectionTab.History)
                {
                    _incidentId = Guid.Parse(episode!);
                }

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

            results.Children.Add(Band(Cells("74,36,1.1*,2.5*,Auto", Caption($"{at.LocalDateTime:T}"), node,
                Tight(Label(pc.Name), Caption(category)), Tight(Label(description, 14, color), Caption(note)), open)));
        }
    }

    private void ShowCommand(FleetWorkstation pc, FleetCommandTrace trace)
    {
        SelectedLink = null;

        ResetFilters();

        _tab = SectionTab.Activity;
        _filterLink = pc.LinkId;
        _topic = Array.IndexOf(EventTypes, "Command");
        _commandId = trace.Id;
        _expanded = (pc.LinkId, trace.Id.ToString());

        Render();
    }

    private Control CommandRow(FleetWorkstation pc, FleetActivity item, FleetCommandTrace trace)
    {
        var key = (pc.LinkId, trace.Id.ToString());
        var expanded = _expanded == key;

        var tone = trace.Outcome switch
        {
            CommandOutcome.Completed => "SuccessBrush",
            CommandOutcome.Rejected => "ErrorBrush",
            CommandOutcome.Unconfirmed => "WarningBrush",
            _ => "PrimaryBrush"
        };

        var status = trace.Outcome?.ToString() ?? "Requested";
        var location = item.GpuId is null ? pc.Name : $"{pc.Name} · {GpuName(pc, item.GpuId)}";

        var toggle = Choice(expanded ? "Hide details" : "Command details", false, () =>
        {
            _expanded = expanded ? null : key;
            RefreshArchiveRows();
        });

        var heading = Cells("74,36,1.1*,2.5*,Auto", Caption($"{item.Timestamp.LocalDateTime:T}"),
            Marker("Command", tone), Tight(Label(location), Caption("Command")),
            Tight(Label(item.Description, 14), Label(status, 13, tone)), toggle);

        var row = Stack(heading);

        if (expanded)
        {
            var details = Stack(IconTitle("Command", $"Requested by {_dashboard!.Manager}", "PrimaryBrush"),
                Caption($"{trace.RequestedAt.LocalDateTime:T}   ·   Requested   ·   {item.Description}"));

            if (trace.InterruptedAt is { } interrupted)
            {
                details.Children.Add(Label($"{interrupted.LocalDateTime:T}   ·   Unconfirmed   ·   No final result received", 13, "WarningBrush"));
            }

            if (trace.ConfirmedAt is { } confirmed)
            {
                var source = trace.InterruptedAt.HasValue ? "Recovered from the agent’s saved result" : "Command result";
                details.Children.Add(Label($"{confirmed.LocalDateTime:T}   ·   {status}   ·   {source}", 13, tone));
            }
            else if (trace.Outcome == CommandOutcome.Unconfirmed)
            {
                details.Children.Add(Caption("RTX Lens checks the saved result when the agent reconnects. Verify the workstation before retrying."));
            }

            details.Children.Add(Pair(Caption($"Command ID · {trace.Id:N}   ·   No automatic retry"),
                IconChoice("View PC", "Next", false, () => Inspect(pc.LinkId, null))));

            var frame = Surface(details, tone, "InsetBrush");
            frame.BorderThickness = new Thickness(3, 0, 0, 0);
            frame.CornerRadius = new CornerRadius(0);

            row.Children.Add(frame);
        }

        return Band(row);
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
            Values(item.Evidence, item.Status == "Active" ? "ErrorBrush" : "TextBrush"),
            Message(item.Status, item.Status switch { "Active" => "error", "Cleared" => "success", _ => "info" }, true),
            Disclosure(expanded, () =>
            {
                _expanded = expanded ? null : key;
                RefreshArchiveRows();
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
