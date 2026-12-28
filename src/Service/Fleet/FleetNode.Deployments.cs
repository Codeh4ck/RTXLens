using System.Security.Cryptography;
using System.Text.Json;
using RTXLens.Contracts.Fleet;
using static RTXLens.Contracts.Fleet.DeploymentStatus;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    internal static string DeploymentChecksum(DeploymentField[] fields) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields, AppJsonContext.Default.DeploymentFieldArray)));

    public WorkstationDeployment[] ReadDeployment(Guid id)
    {
        using (_fleetStateLock.EnterScope())
        {
            return Archive.ReadDeployment(id);
        }
    }

    public void Deploy(DeploymentRequest request)
    {
        using (_fleetStateLock.EnterScope())
        {
            if (!Enum.IsDefined(request.Action)
                || request.Selected is not { Length: > 0 and <= 500 }
                || request.Selected.Any(s => s is not { Changes.Length: <= 512 })
                || request.Selected.DistinctBy(s => s.LinkId).Count() != request.Selected.Length)
            {
                throw new ArgumentException("Select distinct workstations to deploy.");
            }

            var dashboard = Dashboard(null, null, true);
            var review = request.Action == DeploymentAction.Publish ? DeploymentPreview.Review(dashboard, request.PolicyId) : [];
            var priorBatch = request.DeploymentId is { } batch ? Archive.ReadDeployment(batch) : [];

            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var updates = new List<WorkstationDeployment>();

            foreach (var (link, deploymentFields, includeOffline, confirmation) in request.Selected)
            {
                var pc = dashboard.Workstations.SingleOrDefault(p => p.LinkId == link) ?? throw new ArgumentException("Workstation removed.");
                var active = Archive.InProgress(link);
                var prior = priorBatch.SingleOrDefault(d => d.LinkId == link && d.Id == request.DeploymentId);

                if (active?.Status == Sending)
                {
                    throw new ArgumentException("An agent is already applying this deployment.");
                }

                if (request.Action == DeploymentAction.Cancel)
                {
                    if (prior is not { Status: Pending })
                    {
                        throw new ArgumentException("Only pending work can be cancelled.");
                    }

                    updates.Add(prior with { Status = Cancelled, Detail = "Cancelled by manager", Updated = now });
                    continue;
                }

                WorkstationDeployment row;
                if (request.Action == DeploymentAction.Publish)
                {
                    var plan = review.SingleOrDefault(p => p.LinkId == link) ?? throw new ArgumentException("No matching policy.");

                    if (plan.Blocker is not null
                        || !plan.Changes.SequenceEqual(deploymentFields)
                        || (plan.Offline && !includeOffline)
                        || plan.Risk != confirmation)
                    {
                        throw new ArgumentException("Review changed settings, safety checks and offline targets again.");
                    }

                    var name = dashboard.Policies.FirstOrDefault(p => p.Id == request.PolicyId)?.Name ?? "Effective policies";
                    row = new(id, link, pc.Name, name, now, now, plan.Changes, DeploymentChecksum(plan.Changes), Pending,
                        plan.Offline ? "Awaiting reconnect" : "Queued for validation");
                }
                else
                {
                    if (prior is null || !prior.Changes.SequenceEqual(deploymentFields) || active is not null)
                    {
                        throw new ArgumentException("Refresh deployment details first.");
                    }

                    if (request.Action == DeploymentAction.Rollback)
                    {
                        if (!prior.CanRollback || prior.Status != Applied || pc.Connection != FleetConnection.Connected)
                        {
                            throw new ArgumentException("Only the latest applied deployment on a connected PC can be restored.");
                        }

                        row = new(id, link, pc.Name, "Restore · " + prior.Name, now, now, prior.Changes,
                            prior.Checksum, Pending, "Restoring previous settings") { RollbackOf = prior.Id };
                    }
                    else
                    {
                        if (prior.Status is not (Blocked or Failed)
                            || prior.Confirmation != confirmation
                            || dashboard.Deployments.Any(d => d.LinkId == link && d.Created > prior.Created && d.Status != Cancelled))
                        {
                            throw new ArgumentException("This attempt is no longer eligible. Review current policies.");
                        }

                        row = prior with
                        {
                            Status = Pending, Updated = now, Detail = "Rechecking on agent", ConfirmedAt = confirmation is null ? null : now
                        };
                    }
                }

                if (JsonSerializer.SerializeToUtf8Bytes(row, AppJsonContext.Default.WorkstationDeployment).Length > 256 * 1024)
                {
                    throw new ArgumentException("Select fewer settings or devices.");
                }

                if (active is not null)
                {
                    updates.Add(active with { Status = Superseded, Detail = "Replaced by a newer deployment", Updated = now });
                }

                updates.Add(row);
            }

            Archive.SaveDeployments(updates);

            foreach (var row in updates)
            {
                RecordActivity(row.LinkId, $"{row.Name} · {row.Status}", "Deployment");
            }
        }
    }

    private WorkstationDeployment? ExchangeDeployment(FleetSessionMessage message, bool available)
    {
        var link = message.LinkId;
        if (Archive.InProgress(link) is not { } row)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;

        if (message.DeploymentResult is { } result)
        {
            if (row.Status != Sending || result.Id != row.Id || result.Checksum != row.Checksum
                || result.Detail is not { Length: <= 512 } || result.Confirmation is { Length: > 128 }
                || result.Status is not (Applied or RolledBack or Blocked or Failed or RecoveryFailed)
                || (result.Status == Applied && row.RollbackOf.HasValue)
                || (result.Status == RolledBack && !row.RollbackOf.HasValue))
            {
                throw new InvalidDataException("Unexpected deployment result.");
            }

            var updates = new List<WorkstationDeployment>();

            if (result.Status is (Applied or RolledBack) && Archive.Deployments.FirstOrDefault(d => d.LinkId == link && d.CanRollback) is { } previous)
            {
                var old = Archive.ReadDeployment(previous.Id).Single(d => d.LinkId == link);
                updates.Add(old with { CanRollback = false });
            }

            updates.Add(row with
            {
                Status = result.Status,
                Detail = result.Detail,
                Updated = now,
                CanRollback = result.Status == Applied,
                Confirmation = result.Confirmation
            });

            Archive.SaveDeployments(updates);
            RecordActivity(link, $"{row.Name} · {result.Status} · {result.Detail}", "Deployment");

            return null;
        }

        if (!available)
        {
            return null;
        }

        if (row.Status == Pending)
        {
            row = row with { Status = Sending, Detail = "Validating on agent", Updated = now };
            Archive.SaveDeployments([row]);
        }

        return row;
    }
}
