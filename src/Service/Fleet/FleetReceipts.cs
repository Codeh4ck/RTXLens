using System.Globalization;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed class FleetReceipts(string path) : IDisposable
{
    private FleetDatabase? _database;

    private FleetDatabase Open()
    {
        if (_database is { } existing)
        {
            return existing;
        }

        var db = new FleetDatabase(path);
        try
        {
            db.Execute("""
                       CREATE TABLE IF NOT EXISTS receipts (
                           link TEXT NOT NULL, id TEXT NOT NULL, stamp INTEGER NOT NULL,
                           outcome INTEGER NOT NULL, PRIMARY KEY(link,id))
                       """);

            return _database = db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    public bool Reserve(Guid link, Guid id)
    {
        var db = Open();

        db.Execute("INSERT OR IGNORE INTO receipts(link,id,stamp,outcome) VALUES(?,?,?,?)",
            link.ToString("N"), id.ToString("N"), DateTimeOffset.UtcNow.UtcTicks.ToString(CultureInfo.InvariantCulture),
            ((int)CommandOutcome.Unconfirmed).ToString(CultureInfo.InvariantCulture));

        var added = false;
        db.Query("SELECT changes(),''", (count, _) => added = count == 1);

        return added;
    }

    public void Complete(Guid link, WorkstationResult result)
    {
        if (result.Outcome != CommandOutcome.Unconfirmed)
        {
            Open().Execute("UPDATE receipts SET outcome=? WHERE link=? AND id=?",
                ((int)result.Outcome).ToString(CultureInfo.InvariantCulture), link.ToString("N"), result.Id.ToString("N"));
        }
    }

    public CommandOutcome? Find(Guid link, Guid id)
    {
        CommandOutcome? outcome = null;
        if (_database is not null || File.Exists(path))
        {
            Open().Query("SELECT outcome,'' FROM receipts WHERE link=? AND id=?", (code, _) => outcome = (CommandOutcome)code,
                link.ToString("N"), id.ToString("N"));
        }

        return outcome;
    }

    public void Prune(DateTimeOffset cutoff)
    {
        if (_database is not null || File.Exists(path))
        {
            Open().Execute("DELETE FROM receipts WHERE stamp<?", cutoff.UtcTicks.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void Forget(Guid link)
    {
        if (_database is not null || File.Exists(path))
        {
            Open().Execute("DELETE FROM receipts WHERE link=?", link.ToString("N"));
        }
    }

    public void Dispose() => _database?.Dispose();
}
