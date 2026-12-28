using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetArchive : IDisposable
{
    internal static readonly TimeSpan CheckpointInterval = TimeSpan.FromHours(6);
    private readonly Lock _storageLock = new();
    private readonly FleetDatabase _database;
    private readonly Timer _flushTimer;
    private readonly List<Action> _pending = [];
    private readonly Action<IOException> _onError;

    private static AppJsonContext Json => AppJsonContext.Default;
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Key(Guid id) => id.ToString("N");

    private bool _disposed;

    public DateTimeOffset ClearedAt { get; private set; }

    public FleetArchive(string path, Action<IOException> onError)
    {
        _onError = onError;
        _database = new FleetDatabase(path);

        try
        {
            _database.Execute("""
                CREATE TABLE IF NOT EXISTS records (
                    link TEXT NOT NULL, kind TEXT NOT NULL, id TEXT NOT NULL,
                    stamp INTEGER NOT NULL, body TEXT NOT NULL, UNIQUE(link, kind, id))
                """);

            _database.Execute("CREATE INDEX IF NOT EXISTS expiry ON records(stamp)");
            _database.Execute("CREATE INDEX IF NOT EXISTS recent ON records(link, kind, stamp DESC)");
            _database.Execute("CREATE TABLE IF NOT EXISTS clear_time (stamp INTEGER NOT NULL)");

            _database.Query("SELECT stamp, '' FROM clear_time", (stamp, _) => ClearedAt = new(stamp, TimeSpan.Zero));
            _database.Execute("CREATE TABLE IF NOT EXISTS workstation_groups (id TEXT PRIMARY KEY, body TEXT NOT NULL)");

            _database.Query("SELECT 0,body FROM workstation_groups ORDER BY rowid", (_, body) => _groups.Add(JsonSerializer.Deserialize(body, Json.FleetGroup)!));

            _database.Execute("CREATE TABLE IF NOT EXISTS policies (id TEXT PRIMARY KEY, body TEXT NOT NULL)");
            _database.Query("SELECT 0,body FROM policies ORDER BY rowid", (_, body) => _policies.Add(JsonSerializer.Deserialize(body, Json.FleetPolicy)!));

            LoadDeployments();

            _flushTimer = new Timer(_ => FlushPending());
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private void Queue(Action write, bool eventRecord)
    {
        using (_storageLock.EnterScope())
        {
            if (_pending.Count >= 128)
            {
                Flush();
            }

            _pending.Add(write);

            if (eventRecord)
            {
                Changes++;
            }

            if (_pending.Count == 1)
            {
                _flushTimer.Change(250, Timeout.Infinite);
            }
        }
    }

    private void FlushPending()
    {
        using (_storageLock.EnterScope())
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                Flush();
            }
            catch (IOException error)
            {
                _onError(error);
                _flushTimer.Change(30000, Timeout.Infinite);
            }
        }
    }

    private void Transaction(Action work)
    {
        _database.Execute("BEGIN IMMEDIATE");

        try
        {
            work();
            _database.Execute("COMMIT");
        }
        catch
        {
            _database.Execute("ROLLBACK");
            throw;
        }
    }

    private void Flush()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        Transaction(() =>
        {
            foreach (var write in _pending)
            {
                write();
            }
        });

        _pending.Clear();
    }

    private void Save<T>(Guid link, string kind, string id, DateTimeOffset time, T data, JsonTypeInfo<T> type) =>
        Queue(() => _database.Execute($"""
                                       INSERT INTO records(link,kind,id,stamp,body) VALUES(?,?,?,?,?)
                                       ON CONFLICT(link,kind,id) DO UPDATE SET stamp=excluded.stamp, body=excluded.body
                                       WHERE excluded.stamp >= records.stamp AND
                                         (excluded.body <> records.body OR
                                          (records.kind='state' AND excluded.stamp - records.stamp >= {CheckpointInterval.Ticks}))
                                       """, Key(link), kind, id, Number(time.UtcTicks), JsonSerializer.Serialize(data, type)), kind is "incident" or "activity" or "reaction");

    public void SaveActivity(FleetActivity item) =>
        Save(item.LinkId, "activity", Guid.NewGuid().ToString("N"), item.Timestamp, item, Json.FleetActivity);

    public void SaveReaction(FleetActivity item) =>
        Save(item.LinkId, "reaction", Number(item.Timestamp.UtcTicks) + item.Description, item.Timestamp, item, Json.FleetActivity);

    public DateTimeOffset LatestStamp(Guid link, string kind)
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            DateTimeOffset time = default;
            _database.Query("SELECT stamp,'' FROM records WHERE link=? AND kind=? ORDER BY stamp DESC LIMIT 1",
                (stamp, _) => time = new(stamp, TimeSpan.Zero), Key(link), kind);

            return time;
        }
    }

    public FleetIncident[] Recent(Guid link)
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            var items = new List<FleetIncident>();
            _database.Query("SELECT stamp,body FROM records WHERE link=? AND kind='incident' ORDER BY stamp DESC LIMIT 100",
                (_, body) => items.Add(JsonSerializer.Deserialize(body, Json.FleetIncident)!), Key(link));

            return [.. items];
        }
    }

    public void SaveIncident(Guid link, FleetIncident item) =>
        Save(link, "incident", Key(item.Id), item.EndedAt ?? item.StartedAt, item, Json.FleetIncident);

    public void SaveState(Guid link, DateTimeOffset time, FleetStationState state) =>
        Save(link, "state", "", time, state, Json.FleetStationState);

    public void SaveReading(Guid link, FleetLastReading reading) =>
        Save(link, "reading", "", reading.ObservedAt, reading, Json.FleetLastReading);

    private T? Latest<T>(Guid link, string kind, JsonTypeInfo<T> type) where T : class
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            T? item = null;
            _database.Query("SELECT stamp,body FROM records WHERE link=? AND kind=? AND id=''",
                (_, body) => item = JsonSerializer.Deserialize(body, type), Key(link), kind);

            return item;
        }
    }

    public FleetStationState? State(Guid link) => Latest(link, "state", Json.FleetStationState);
    public FleetLastReading? Reading(Guid link) => Latest(link, "reading", Json.FleetLastReading);

    public List<FleetActivity> Activity()
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            var items = new List<FleetActivity>();
            _database.Query("SELECT stamp,body FROM records WHERE kind IN ('activity','reaction') ORDER BY stamp DESC LIMIT 200",
                (_, body) => items.Add(JsonSerializer.Deserialize(body, Json.FleetActivity)!));

            return items;
        }
    }

    public FleetHistoryPage History(Guid link, long? before = null)
    {
        var items = Page(link, before, "kind='incident'", Json.FleetIncident, out var next);
        return new(items, next);
    }

    public FleetActivityPage Activities(Guid link, long? before = null)
    {
        var items = Page(link, before, "kind IN ('activity','reaction')", Json.FleetActivity, out var next);
        return new(items, next);
    }

    private T[] Page<T>(Guid link, long? before, string predicate, JsonTypeInfo<T> type, out long? cursor)
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            var items = new List<T>();
            long last = 0;
            long? next = null;

            _database.Query($"""
                             SELECT rowid,body FROM records WHERE link=? AND {predicate} AND rowid < ?
                             ORDER BY rowid DESC LIMIT 101
                             """, (row, body) =>
            {
                if (items.Count == 100)
                {
                    next = last;
                    return;
                }

                last = row;
                items.Add(JsonSerializer.Deserialize(body, type)!);
            }, Key(link), Number(before ?? long.MaxValue));

            cursor = next;
            return [.. items];
        }
    }

    public void Forget(Guid link, FleetPermissions? remaining = null)
    {
        using (_storageLock.EnterScope())
        {
            Flush();

            if (remaining is null)
            {
                PruneDeployments(default, link);
                foreach (var group in _groups.Where(g => g.Members.Contains(link)).ToArray())
                {
                    SaveGroup(group with { Members = [.. group.Members.Where(id => id != link)] });
                }

                _database.Execute("DELETE FROM records WHERE link=?", Key(link));
                return;
            }

            if (!remaining.Value.HasFlag(FleetPermissions.History))
            {
                _database.Execute("DELETE FROM records WHERE link=? AND kind='incident'", Key(link));
            }

            if ((remaining.Value & (FleetPermissions.Monitor | FleetPermissions.Notifications)) == 0)
            {
                _database.Execute("DELETE FROM records WHERE link=? AND kind='activity' AND id GLOB 'ack:*'", Key(link));
            }

            if (!remaining.Value.HasFlag(FleetPermissions.Monitor))
            {
                _database.Execute("DELETE FROM records WHERE link=? AND kind IN ('reading','state','reaction')", Key(link));
            }
        }
    }

    public void Prune(DateTimeOffset cutoff)
    {
        using (_storageLock.EnterScope())
        {
            Flush();
            PruneDeployments(cutoff);

            _database.Execute("DELETE FROM records WHERE stamp < ?", Number(cutoff.UtcTicks));
            Changes++;
        }
    }

    public void Clear(DateTimeOffset now)
    {
        using (_storageLock.EnterScope())
        {
            Transaction(() =>
            {
                _database.Execute("DELETE FROM records");
                _database.Execute("DELETE FROM clear_time");
                _database.Execute("INSERT INTO clear_time VALUES(?)", Number(now.UtcTicks));
            });

            _pending.Clear();
            PruneDeployments(now);

            Changes++;

            ClearedAt = now;
            _database.Execute("VACUUM");
        }
    }

    public void Dispose()
    {
        using (_storageLock.EnterScope())
        {
            _disposed = true;
            _flushTimer.Dispose();

            try
            {
                Flush();
            }
            catch (IOException error)
            {
                _onError(error);
            }
            finally
            {
                _database.Dispose();
            }
        }
    }
}
