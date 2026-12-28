using System.Text.Json;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetArchive
{
    private readonly Dictionary<(Guid Link, Guid Id), WorkstationDeployment> _deployments = [];

    private WorkstationDeployment[]? _summaries;

    public WorkstationDeployment[] Deployments => _summaries ??=
    [
        .. _deployments.Values
            .OrderByDescending(d => d.Created).Select(d => d with { Changes = [] })
    ];

    private void Remember(WorkstationDeployment row)
    {
        _deployments[(row.LinkId, row.Id)] = row.Status is DeploymentStatus.Pending or DeploymentStatus.Sending ? row : row with { Changes = [] };
        _summaries = null;
    }

    public WorkstationDeployment[] ReadDeployment(Guid id)
    {
        using (_storageLock.EnterScope())
        {
            var rows = new List<WorkstationDeployment>();

            _database.Query("SELECT 0,body FROM deployments WHERE id=?",
                (_, body) => rows.Add(JsonSerializer.Deserialize(body, Json.WorkstationDeployment)!), Key(id));

            return [.. rows];
        }
    }

    private void LoadDeployments()
    {
        _database.Execute("CREATE TABLE IF NOT EXISTS deployments(link TEXT, id TEXT, body TEXT NOT NULL, PRIMARY KEY(link,id))");
        _database.Execute("CREATE INDEX IF NOT EXISTS deployment_id ON deployments(id)");

        _database.Query("SELECT 0,body FROM deployments", (_, body) =>
        {
            var row = JsonSerializer.Deserialize(body, Json.WorkstationDeployment)!;
            Remember(row);
        });
    }

    private void PruneDeployments(DateTimeOffset cutoff, Guid? forget = null)
    {
        var expired = _deployments.Values
            .Where(d => forget.HasValue
                ? d.LinkId == forget
                : d.Updated < cutoff && d is { CanRollback: false, Status: not (DeploymentStatus.Pending or DeploymentStatus.Sending) })
            .ToArray();

        if (expired.Length == 0)
        {
            return;
        }

        Transaction(() =>
        {
            foreach (var d in expired)
            {
                _database.Execute("DELETE FROM deployments WHERE link=? AND id=?", Key(d.LinkId), Key(d.Id));
            }
        });

        _summaries = null;

        foreach (var d in expired)
        {
            _deployments.Remove((d.LinkId, d.Id));
        }
    }

    public WorkstationDeployment? InProgress(Guid link) => _deployments.Values.FirstOrDefault(d =>
        d.LinkId == link && d.Status is DeploymentStatus.Pending or DeploymentStatus.Sending);

    public void SaveDeployments(IEnumerable<WorkstationDeployment> changes)
    {
        using (_storageLock.EnterScope())
        {
            var rows = changes.ToArray();

            Transaction(() =>
            {
                foreach (var row in rows)
                {
                    _database.Execute("INSERT OR REPLACE INTO deployments(link,id,body) VALUES(?,?,?)",
                        Key(row.LinkId), Key(row.Id), JsonSerializer.Serialize(row, Json.WorkstationDeployment));
                }
            });

            foreach (var row in rows)
            {
                Remember(row);
            }

            Changes++;
        }
    }
}
