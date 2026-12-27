using System.Text.Json;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetArchive
{
    private readonly List<FleetGroup> _groups = [];
    public long Changes { get; private set; }
    public FleetGroup[] Groups => [.. _groups];

    public FleetGroup SaveGroup(FleetGroup group)
    {
        using (_storageLock.EnterScope())
        {
            group = group with { Name = group.Name.Trim() };
            var index = _groups.FindIndex(g => g.Id == group.Id);

            if (group.Id != Guid.Empty && index < 0)
            {
                throw new ArgumentException("This group no longer exists.");
            }

            if (!group.CanSaveName(_groups))
            {
                throw new ArgumentException($"Choose a unique group name of up to {FleetGroup.MaxNameLength} characters.");
            }

            var saved = new FleetGroup(index < 0 ? Guid.NewGuid() : group.Id, group.Name, [.. group.Members.Distinct().Order()]);
            if (index >= 0 && _groups[index].Name == group.Name && _groups[index].Members.SequenceEqual(saved.Members))
            {
                return _groups[index];
            }

            _database.Execute("""
                INSERT INTO workstation_groups(id,body) VALUES(?,?)
                ON CONFLICT(id) DO UPDATE SET body=excluded.body
                """, Key(saved.Id), JsonSerializer.Serialize(saved, Json.FleetGroup));

            if (index < 0)
            {
                _groups.Add(saved);
            }
            else
            {
                _groups[index] = saved;
            }

            return saved;
        }
    }

    public void DeleteGroup(Guid id)
    {
        using (_storageLock.EnterScope())
        {
            _database.Execute("DELETE FROM workstation_groups WHERE id=?", Key(id));
            _groups.RemoveAll(g => g.Id == id);
        }
    }

    public FleetArchivePage Browse(FleetArchiveQuery query, FleetWorkstation[] stations, DateTimeOffset cutoff, CancellationToken token)
    {
        var page = new TimelinePage(query);

        using (_storageLock.EnterScope())
        {
            Flush();

            var start = Number(query.From is { } from && from > cutoff ? from.UtcTicks : cutoff.UtcTicks);
            foreach (var pc in stations)
            {
                token.ThrowIfCancellationRequested();

                var cards = pc.Telemetry?.Gpus ?? pc.LastReading?.Gpus ?? [];
                var gpu = query.GpuNumber is { } number ? cards.ElementAtOrDefault(number - 1) : null;

                if (query.GpuNumber.HasValue && gpu is null)
                {
                    continue;
                }

                var link = pc.LinkId;

                if (!query.CommandId.HasValue && pc.Permissions.HasFlag(FleetPermissions.History) && (!query.Activity || query.Category is null or "Incident"))
                {
                    var sql = "SELECT rowid,body FROM records WHERE link=? AND kind='incident' AND stamp>=?";
                    string[] parameters = [Key(link), start];

                    if (query.IncidentId is { } incidentId)
                    {
                        sql += " AND id=?";
                        parameters = [.. parameters, Key(incidentId)];
                    }
                    else if (query is { Activity: true, Until: { } until })
                    {
                        sql += " AND stamp<?";
                        parameters = [.. parameters, Number(until.UtcTicks)];
                    }

                    _database.Query(sql, (row, body) =>
                    {
                        token.ThrowIfCancellationRequested();

                        var incident = JsonSerializer.Deserialize(body, Json.FleetIncident)!;
                        if ((gpu is not null && (gpu.DeviceId is null || gpu.DeviceId != incident.GpuDeviceId))
                            || (query.Status is not null && query.Status != incident.Status)
                            || (query is { Activity: false, Category: not null } && query.Category != Topic(incident)))
                        {
                            return;
                        }

                        var timestamp = query.Activity ? incident.EndedAt : incident.StartedAt;
                        if (timestamp is { } time)
                        {
                            page.Include(new(link, new(time, Number(row)), Incident: incident));
                        }
                    }, parameters);
                }

                if (!query.Activity)
                {
                    continue;
                }

                if (!query.CommandId.HasValue && query.Category is (null or "Warning") && query.Status is (null or "Active"))
                {
                    foreach (var warning in pc.Telemetry?.Warnings ?? [])
                    {
                        if (gpu is null || gpu.Id == warning.GpuId)
                        {
                            page.Include(new(link, new(warning.StartedAt, Key(link) + ":" + warning.EpisodeId), Warning: warning));
                        }
                    }
                }

                if (query.Category is not ("Warning" or "Incident"))
                {
                    var sql = "SELECT rowid,body FROM records WHERE link=? AND kind IN ('activity','reaction') AND stamp>=? AND stamp<?";
                    string[] parameters = [Key(link), start, Number(query.Until?.UtcTicks ?? long.MaxValue)];

                    if (query.CommandId is { } id)
                    {
                        sql += " AND id IN (?,?)";
                        parameters = [.. parameters, "open:" + Key(id), "done:" + Key(id)];
                    }

                    _database.Query(sql, (row, body) =>
                    {
                        token.ThrowIfCancellationRequested();

                        var activity = JsonSerializer.Deserialize(body, Json.FleetActivity)!;

                        if ((query.CommandId is null || activity.Command?.Id == query.CommandId)
                            && (gpu is null || gpu.Id == activity.GpuId)
                            && (query.Status is null || query.Status == ActivityStatus(activity))
                            && (query.Category is null || query.Category == activity.Category)
                            && (activity.Category != "Protection" || pc.Permissions.HasFlag(FleetPermissions.Monitor)))
                        {
                            page.Include(new(link, new(activity.Timestamp, Number(row)), Activity: activity));
                        }
                    }, parameters);
                }
            }
        }

        return page.Result();
    }

    private static string? ActivityStatus(FleetActivity activity) => activity.Category switch
    {
        "Connection" when activity.Description.StartsWith("Connected", StringComparison.Ordinal) => "Connected",
        "Connection" when activity.Description == "Disconnected" => "Offline",
        "Command" when activity.Command is { } trace => trace.Outcome?.ToString() ?? "Requested",
        "Acknowledgment" => "Acknowledged",
        "Command" when activity.Description.StartsWith("Requested · ", StringComparison.Ordinal) => "Requested",
        "Command" => activity.Description[(activity.Description.LastIndexOf(' ') + 1)..],
        _ => null
    };

    private static string Topic(FleetIncident item) => item.Evidence?.Unit switch
    {
        SensorUnit.Amperes or SensorUnit.Percent => "Current",
        SensorUnit.Volts => "Voltage",
        SensorUnit.Celsius => "Temperature",
        _ => "Other"
    };

    private sealed class TimelinePage(FleetArchiveQuery query)
    {
        private readonly PriorityQueue<FleetArchiveEntry, FleetArchiveCursor> _items =
            new(Comparer<FleetArchiveCursor>.Create((a, b) => query.Newer ? Compare(b, a) : Compare(a, b)));

        private int _total;
        private int _ahead;

        private static int Compare(FleetArchiveCursor a, FleetArchiveCursor b)
        {
            var time = a.Time.CompareTo(b.Time);
            return time != 0 ? time : string.CompareOrdinal(a.Key, b.Key);
        }

        public void Include(FleetArchiveEntry item)
        {
            if (item.Cursor.Time < query.From || item.Cursor.Time >= query.Until)
            {
                return;
            }

            _total++;

            if (query.Anchor is { } anchor)
            {
                var order = Compare(item.Cursor, anchor);

                if (query.Newer ? order <= 0 : order >= 0)
                {
                    if (!query.Newer)
                    {
                        _ahead++;
                    }
                    return;
                }

                if (query.Newer)
                {
                    _ahead++;
                }
            }

            if (_items.Count < FleetArchiveQuery.PageSize)
            {
                _items.Enqueue(item, item.Cursor);
            }
            else
            {
                _items.EnqueueDequeue(item, item.Cursor);
            }
        }

        public FleetArchivePage Result()
        {
            var rows = new FleetArchiveEntry[_items.Count];

            for (var i = 0; i < rows.Length; i++)
            {
                rows[query.Newer ? i : rows.Length - i - 1] = _items.Dequeue();
            }

            return new(rows, query.Newer ? _ahead - rows.Length : _ahead, _total);
        }
    }
}
