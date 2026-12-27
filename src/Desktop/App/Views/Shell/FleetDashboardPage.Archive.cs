using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using RTXLens.Contracts.Fleet;
using static RTXLens.App.Views.Shell.DesktopControls;
using static RTXLens.App.Views.Configuration.WarningsConfigurationView;

namespace RTXLens.App.Views.Shell;

internal sealed partial class FleetDashboardPage
{
    private static readonly string[] HistoryTypes = ["All types", "Current", "Voltage", "Temperature", "Other"];
    private static readonly string[] EventTypes = ["All events", "Connection", "Warning", "Protection", "Command", "Incident", "Acknowledgment"];
    private static readonly string[] Statuses = ["All statuses", "Active", "Cleared", "Ended", "Interrupted"];
    private static readonly string[] ActivityStatuses = [.. Statuses, "Connected", "Offline", "Requested", "Completed", "Rejected", "Unconfirmed", "Acknowledged"];
    private static readonly string[] Ranges = ["All retained", "Today", "Yesterday", "Last 7 days", "Last 30 days", "Custom dates"];

    private string[] StatusOptions => _tab == SectionTab.History ? Statuses : ActivityStatuses;
    private DateTime _archiveDay;

    private int _gpuNumber;
    private int _status;
    private int _range;
    private DateTime _from;
    private DateTime _through;
    private Guid? _incidentId;
    private Guid? _commandId;
    private FleetArchiveCursor? _anchor;
    private bool _newer;
    private FleetArchivePage? _archivePage;
    private CancellationTokenSource? _archiveRequest;

    private void ResetArchive()
    {
        _gpuNumber = _status = _range = 0;
        _through = DateTime.Today;
        _from = _through.AddDays(-6);
        _incidentId = _commandId = null;
        _anchor = null;
        _newer = false;
    }

    private void ChangeArchiveFilter()
    {
        _expanded = null;
        _incidentId = _commandId = null;
        _anchor = null;
        _newer = false;

        Render();
    }

    private Control ArchiveFilters(FleetDashboard dashboard)
    {
        var pcs = dashboard.Workstations;
        var index = Array.FindIndex(pcs, p => p.LinkId == _filterLink);

        if (index < 0)
        {
            _filterLink = null;
        }

        var types = _tab == SectionTab.History ? HistoryTypes : EventTypes;
        var cards = index >= 0 ? Cards(pcs[index]) : [];
        var count = index >= 0 ? cards.Length : pcs.Select(pc => Cards(pc).Length).DefaultIfEmpty().Max();

        if (_gpuNumber > count)
        {
            _gpuNumber = 0;
        }

        var fields = new List<Control>
        {
            Field("Workstation", ["All PCs", .. pcs.Select(p => p.Name)], index + 1, i =>
            {
                _filterLink = i == 0 ? null : pcs[i - 1].LinkId;
                _gpuNumber = 0;
            }),
            Field("GPU", ["All GPUs", .. Enumerable.Range(1, count).Select(i => index < 0 ? $"GPU {i}" : $"GPU {i} · {cards[i - 1].Name}")],
                _gpuNumber, i => _gpuNumber = i),
            Field(_tab == SectionTab.History ? "Warning type" : "Event type", types, _topic, i => _topic = i),
            Field("Status", StatusOptions, _status, i => _status = i),
            Field("Date range", Ranges, _range, i => _range = i)
        };

        var columns = AdaptiveCards(w => w < 550 ? 2 : w < 815 ? 3 : fields.Count, [.. fields]);
        var reset = Choice("Reset", false, () => { ResetFilters(); Render(); });
        var row = Pair(columns, reset);

        reset.VerticalAlignment = VerticalAlignment.Bottom;

        var filters = Stack(row);

        if (_range == 5)
        {
            filters.Children.Add(Flow(DateControl("From", _from, d => _from = d), DateControl("Through", _through, d => _through = d)));
        }

        var note = _incidentId.HasValue
            ? "Linked incident · Reset to browse all records"
            : _tab == SectionTab.History
                ? "Incident start · Local time"
                : "Event time · Local time";

        filters.Children.Add(Pair(Caption($"Retention · {dashboard.RetentionDays} {(dashboard.RetentionDays == 1 ? "day" : "days")}"), Caption(note)));
        return Band(filters);

        Control Field(string title, string[] choices, int current, Action<int> set)
        {
            var picker = Filter(choices, current, title, i =>
            {
                if (current != i)
                {
                    set(i);
                    ChangeArchiveFilter();
                }
            });

            picker.HorizontalAlignment = HorizontalAlignment.Stretch;
            picker.MaxWidth = double.PositiveInfinity;

            return Tight(Caption(title), picker);
        }

        Control DateControl(string title, DateTime value, Action<DateTime> set)
        {
            var picker = new CalendarDatePicker
            {
                SelectedDate = value,
                DisplayDateEnd = DateTime.Today,
                Width = 185
            };

            AutomationProperties.SetName(picker, title);

            picker.SelectedDateChanged += (_, _) =>
            {
                if (picker.SelectedDate is { } day && day.Date != value)
                {
                    set(day.Date);
                    ChangeArchiveFilter();
                }
            };

            return Tight(Caption(title), picker);
        }
    }

    private void CancelArchiveRequest()
    {
        _archiveRequest?.Cancel();
        _archiveRequest = null;
        _archivePage = null;
    }

    private void LoadArchive(FleetDashboard dashboard, StackPanel results)
    {
        CancelArchiveRequest();
        var today = _archiveDay = DateTime.Today;

        var (first, last) = _range switch
        {
            1 => (today, today),
            2 => (today.AddDays(-1), today.AddDays(-1)),
            3 => (today.AddDays(-6), today),
            4 => (today.AddDays(-29), today),
            5 => (_from, _through),
            _ => ((DateTime?)null, (DateTime?)null)
        };

        if (first > last)
        {
            results.Children.Add(Band(Message("The start date must be on or before the end date.", "error")));
            return;
        }

        var activity = _tab == SectionTab.Activity;

        var links = dashboard.Workstations
            .Where(pc => _filterLink is null || _filterLink == pc.LinkId)
            .Select(p => p.LinkId);

        var query = new FleetArchiveQuery(activity, [.. links])
        {
            From = first,
            Until = last?.AddDays(1),
            Category = _topic == 0 ? null : (activity ? EventTypes : HistoryTypes)[_topic],
            GpuNumber = _gpuNumber == 0 ? null : _gpuNumber,
            Status = _status == 0 ? null : StatusOptions[_status],
            IncidentId = _incidentId,
            CommandId = _commandId,
            Anchor = _anchor,
            Newer = _newer
        };

        results.Children.Add(Band(Caption("Loading archive…")));
        _ = LoadArchiveAsync(query, results);
    }

    private async Task LoadArchiveAsync(FleetArchiveQuery query, StackPanel results)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
        _archiveRequest = request;

        try
        {
            var page = await _api.BrowseFleetArchiveAsync(query, request.Token);
            if (request != _archiveRequest || request.IsCancellationRequested)
            {
                return;
            }

            if (query.Anchor is not null && page.Items.Length == 0 && page.Total > 0)
            {
                ChangePage(null, false);
                return;
            }

            if (page.Offset == 0)
            {
                _anchor = null;
                _newer = false;
            }

            _archivePage = page;
            RefreshArchiveRows();
        }
        catch (Exception error) when (IsFleetRequestError(error))
        {
            if (request == _archiveRequest && !request.IsCancellationRequested)
            {
                results.Children.Clear();
                results.Children.Add(Band(Pair(Message("Could not read the manager archive.", "error"), Choice("Retry", false, RenderResults))));
            }
        }
        finally
        {
            if (_archiveRequest == request)
            {
                _archiveRequest = null;
            }
        }
    }

    private void ChangePage(FleetArchiveCursor? anchor, bool newer)
    {
        _anchor = anchor;
        _newer = newer;
        _expanded = null;
        _scroll.Offset = default;

        RenderResults();
    }

    private void RefreshArchiveRows()
    {
        if (_archivePage is not { } page || _results is not { } results)
        {
            return;
        }

        results.Children.Clear();

        if (page.Items.Length == 0)
        {
            var empty = _tab == SectionTab.History ? "No shared incidents match this selection." : "No activity matches this selection.";
            results.Children.Add(Band(Message(empty, "info")));

            return;
        }

        ArchiveRows(page, results);

        var end = page.Offset + page.Items.Length;

        var newer = IconChoice("Newer", "Previous", false, () => ChangePage(page.Items[0].Cursor, true));
        newer.IsEnabled = page.Offset > 0;

        var older = IconChoice("Older", "Next", false, () => ChangePage(page.Items[^1].Cursor, false));
        older.IsEnabled = end < page.Total;

        var noun = (_tab == SectionTab.History ? "incident" : "event") + (page.Total == 1 ? "" : "s");
        var range = Caption($"{page.Offset + 1}–{end} of {page.Total} {noun}");

        var position = Caption($"Page {(page.Offset / FleetArchiveQuery.PageSize) + 1} of {Math.Ceiling((double)page.Total / FleetArchiveQuery.PageSize)}");
        position.VerticalAlignment = VerticalAlignment.Center;

        results.Children.Add(Band(Pair(range, Flow(newer, position, older)), 10, "InsetBrush"));
    }
}
