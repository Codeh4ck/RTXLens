namespace RTXLens.Contracts.Fleet;

public enum DeploymentAction
{
    Publish,
    Retry,
    Cancel,
    Rollback
}

public enum DeploymentStatus
{
    Pending,
    Sending,
    Applied,
    Blocked,
    Failed,
    Cancelled,
    Superseded,
    RolledBack,
    RecoveryFailed
}

public sealed record DeploymentTarget(string? Plugin, string? Device, string? Connector, string? Gpu)
{
    public static DeploymentTarget From(PolicyTarget target) => new(target.Plugin, target.Device, target.Connector, target.GpuId);
}

public sealed record DeploymentField(
    DeploymentTarget Target,
    string Name,
    PolicySetting Key,
    double? Before,
    double Value,
    string Policy,
    PolicyMode Mode,
    bool CanOverride,
    string? ProfileId = null,
    Guid? Binding = null);

public sealed record DeploymentSelection(Guid LinkId, DeploymentField[] Changes, bool IncludeOffline = false, string? Confirmation = null);

public sealed record DeploymentRequest(DeploymentAction Action, DeploymentSelection[] Selected, Guid? PolicyId = null, Guid? DeploymentId = null);

public sealed record DeploymentPreview(Guid LinkId, string Name, bool Offline, DeploymentField[] Changes, string? Blocker, string? Risk)
{
    public static DeploymentPreview[] Review(FleetDashboard fleet, Guid? policyId = null)
    {
        var preview = FleetPolicyPreview.Evaluate(fleet);
        var results = new List<DeploymentPreview>();

        foreach (var pc in fleet.Workstations)
        {
            var applicable = fleet.Policies
                .Where(p => p.Mode != PolicyMode.MonitorOnly && p.Includes(pc.LinkId, fleet.Groups))
                .ToArray();

            if (!applicable.Any(p => policyId is null || p.Id == policyId))
            {
                continue;
            }

            var rows = preview.Decisions.Where(d => d.LinkId == pc.LinkId && d.Preferred.Length > 0).ToArray();
            var offline = pc.Connection != FleetConnection.Connected;
            var missing = preview.Unmatched.FirstOrDefault(u => u.LinkId == pc.LinkId && applicable.Any(p => p.Id == u.PolicyId));
            var issue = rows.Any(d => d.Conflict) ? "Resolve conflicting policies first." : missing?.Reason;

            if (pc.Connection is FleetConnection.Rejected or FleetConnection.Incompatible or FleetConnection.Pending)
            {
                issue ??= "Review workstation enrollment.";
            }

            var changes = new List<DeploymentField>();
            var risks = new List<string>();

            foreach (var row in rows.Where(r => !r.Conflict && (policyId is null || r.Preferred.Any(c => c.Policy.Id == policyId))))
            {
                if (!offline || row.Blocker != "Awaiting live confirmation")
                {
                    issue ??= row.Blocker;
                }

                var mode = row.Preferred.Max(c => c.Policy.Mode);
                var value = row.Preferred[0].Setting.Value;
                var names = string.Join(", ", row.Preferred.Select(c => c.Policy.Name).Order(StringComparer.Ordinal));

                changes.Add(new(DeploymentTarget.From(row.Target), row.Target.Name, row.Field.Key, row.Current?.Value, value, names, mode,
                    row.AllowsOverride,
                    row.Target.ProfileId, row.Field.Key == PolicySetting.Safeguard && Math.Abs(value - 1) < 0.001 ? row.Target.ApprovedBinding : null));

                if (!pc.Permissions.HasFlag(row.Field.Permission) || (mode == PolicyMode.Enforced && !pc.Permissions.HasFlag(FleetPermissions.EnforcePolicies)))
                {
                    issue ??= "Agent permission required.";
                }

                if (row.Target.Unavailable || row.Target.Ambiguous)
                {
                    issue ??= "Hardware or profile requires review.";
                }

                if (row.Field.Area is PolicyArea.Connector or PolicyArea.Reactions && row.Target.ProfileId is null)
                {
                    issue ??= "Choose one enabled warning profile on the agent.";
                }

                if (row.Field.Area == PolicyArea.Reactions && row.Target.GpuId is null)
                {
                    issue ??= "Assign the GPU locally.";
                }

                switch (row.Field.Key)
                {
                    case PolicySetting.LowVoltage or PolicySetting.HighVoltage when row.Target.Plugin == "msi-psu":
                        issue ??= "MSI PSU outputs do not report per-pin voltage.";
                        break;
                    case PolicySetting.Safeguard when Math.Abs(value - 1) < 0.001 && row.Target.ApprovedBinding is null:
                        issue ??= "Approve one local Safeguard+ action for this output.";
                        break;
                }

                if (row.Field.Machine && row.Current is null)
                {
                    issue ??= $"Missing local setting · {row.Field.Label}";
                }

                var gpu = pc.Telemetry?.Gpus.FirstOrDefault(g => g.Id == row.Target.GpuId);

                var measured = row.Field.Key switch
                {
                    PolicySetting.Core => gpu?.CoreCelsius,
                    PolicySetting.Memory => gpu?.VramCelsius,
                    _ => null
                };

                if (measured >= value)
                {
                    risks.Add($"{row.Target.Name} · {row.Field.Label} is at or above the proposed {value:0.#} °C.");
                }

                if (row.Field.Area == PolicyArea.Reactions && Math.Abs(value - 1) < 0.001 && row.Field.Toggle)
                {
                    risks.Add($"{row.Target.Name} · {row.Field.Label} can activate on a warning.");
                }
            }

            if (changes.Count == 0)
            {
                issue ??= "No effective changes for this assignment.";
            }

            results.Add(new(pc.LinkId, pc.Name, offline, [.. changes], issue, risks.Count == 0 ? null : string.Join("\n", risks)));
        }

        return [.. results];
    }
}

public sealed record DeploymentResult(Guid Id, string Checksum, DeploymentStatus Status, string Detail, string? Confirmation = null);

public sealed record WorkstationDeployment(
    Guid Id,
    Guid LinkId,
    string Workstation,
    string Name,
    DateTimeOffset Created,
    DateTimeOffset Updated,
    DeploymentField[] Changes,
    string Checksum,
    DeploymentStatus Status,
    string Detail)
{
    public Guid? RollbackOf { get; init; }
    public string? Confirmation { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
    public bool CanRollback { get; init; }
}

public sealed record ManagedSetting(DeploymentField Field, double? LocalValue);

public sealed record LocalPolicyEdit(Guid DeploymentId, DeploymentTarget Target, PolicySetting Key, double? Value);

public sealed record AgentPolicyReport(Guid Id, string Checksum, DateTimeOffset Applied, ManagedSetting[] Settings, string? Drift = null);