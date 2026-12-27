using System.Text.Json;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetArchive
{
    public bool StartCommand(FleetActivity item)
    {
        using (_storageLock.EnterScope())
        {
            var id = Key(item.Command!.Id);
            var link = Key(item.LinkId);
            var exists = false;

            _database.Query("SELECT 1,'' FROM records WHERE link=? AND kind='activity' AND id IN (?,?)", (_, _) => exists = true, link, "open:" + id, "done:" + id);

            if (exists)
            {
                return false;
            }

            _database.Execute("INSERT INTO records(link,kind,id,stamp,body) VALUES(?,'activity',?,?,?)",
                link, "open:" + id, Number(item.Timestamp.UtcTicks), JsonSerializer.Serialize(item, Json.FleetActivity));

            Changes++;
            return true;
        }
    }

    public void UpdateCommand(FleetActivity item, FleetActivity? acknowledgment = null)
    {
        using (_storageLock.EnterScope())
        {
            var command = item.Command!;
            var id = Key(command.Id);
            var pending = command.Outcome is null or CommandOutcome.Unconfirmed;

            if (acknowledgment is null)
            {
                SaveResult();
            }
            else
            {
                Transaction(() =>
                {
                    SaveResult();
                    InsertAcknowledgment(acknowledgment);
                });
            }

            Changes++;

            void SaveResult() => _database.Execute("UPDATE records SET id=?,body=? WHERE link=? AND kind='activity' AND id=?",
                (pending ? "open:" : "done:") + id, JsonSerializer.Serialize(item, Json.FleetActivity), Key(item.LinkId), "open:" + id);
        }
    }

    public FleetActivity? RecoverInterrupted(Guid link)
    {
        FleetActivity? first = null;
        long cursor = 0;

        while (NextUnconfirmed(link, cursor, out cursor) is { } item)
        {
            if (item.Command is { Outcome: null } trace)
            {
                item = item with { Command = trace with { Outcome = CommandOutcome.Unconfirmed, InterruptedAt = DateTimeOffset.UtcNow } };
                UpdateCommand(item);
            }

            first ??= item;
        }
        return first;
    }

    public FleetActivity? NextUnconfirmed(Guid link, long after, out long cursor)
    {
        using (_storageLock.EnterScope())
        {
            FleetActivity? item = null;
            var position = after;

            _database.Query("""
                            SELECT rowid,body FROM records WHERE link=? AND kind='activity' AND id GLOB 'open:*'
                                AND rowid>? ORDER BY rowid LIMIT 1
                            """, (row, body) =>
            {
                position = row;
                item = JsonSerializer.Deserialize(body, Json.FleetActivity);
            }, Key(link), Number(after));

            cursor = position;
            return item;
        }
    }

    public void Acknowledge(FleetActivity item)
    {
        using (_storageLock.EnterScope())
        {
            InsertAcknowledgment(item);
            Changes++;
        }
    }

    private void InsertAcknowledgment(FleetActivity item) =>
        _database.Execute("INSERT OR IGNORE INTO records(link,kind,id,stamp,body) VALUES(?,'activity',?,?,?)",
            Key(item.LinkId), "ack:" + item.AcknowledgedEpisode, Number(item.Timestamp.UtcTicks), JsonSerializer.Serialize(item, Json.FleetActivity));

    public bool Acknowledged(Guid link, string episode)
    {
        using (_storageLock.EnterScope())
        {
            var found = false;

            _database.Query("SELECT 1,'' FROM records WHERE link=? AND kind='activity' AND id=?",
                (_, _) => found = true, Key(link), "ack:" + episode);

            return found;
        }
    }
}
