namespace RTXLens.Contracts.Fleet;

public sealed record PolicyCandidate(FleetPolicy Policy, PolicyValue Setting);

public sealed record PolicyDecision(
    Guid LinkId,
    PolicyTarget Target,
    PolicyField Field,
    PolicyValue? Current,
    PolicyCandidate[] Candidates,
    PolicyCandidate[] Preferred,
    string? Blocker)
{
    public bool Conflict => Preferred.Length > 1 && Preferred.Any(p => Math.Abs(p.Setting.Value - Preferred[0].Setting.Value) > 0.001);

    public bool AllowsOverride => Preferred.Length > 0 && !Conflict &&
        Preferred.All(p => p.Policy.Mode == PolicyMode.Managed && p.Setting.AllowOverride);

    public double? Proposed(double? localOverride = null) =>
        Conflict || Preferred.Length == 0 ? null :
        AllowsOverride && localOverride is { } value && Field.Valid(value) ? value : Preferred[0].Setting.Value;

    public string Status(PolicyCandidate candidate)
    {
        if (candidate.Policy.Mode == PolicyMode.MonitorOnly)
        {
            if (Current is not { } current || Blocker is not null)
            {
                return "Unknown";
            }

            return Math.Abs(current.Value - candidate.Setting.Value) < 0.001 ? "Compliant" : "Differs";
        }

        if (!Preferred.Contains(candidate))
        {
            return "Overridden";
        }

        if (Conflict)
        {
            return "Conflict";
        }

        return Blocker is null ? "Proposed" : "Blocked";
    }
}

public sealed record PolicyCoverage(Guid LinkId, Guid PolicyId, string Reason);

public sealed record FleetPolicyPreview(PolicyDecision[] Decisions, PolicyCoverage[] Unmatched)
{
    public bool Blocked(Guid link) => Unmatched.Any(u => u.LinkId == link) ||
        Decisions.Any(d => d.LinkId == link && (d.Conflict || d.Blocker is not null));

    public static FleetPolicyPreview Evaluate(FleetDashboard fleet)
    {
        var decisions = new List<PolicyDecision>();
        var missing = new List<PolicyCoverage>();

        foreach (var pc in fleet.Workstations)
        {
            var applicable = fleet.Policies.Where(p => p.Includes(pc.LinkId, fleet.Groups)).ToArray();
            if (applicable.Length == 0)
            {
                continue;
            }

            var targets = pc.State?.PolicyTargets ?? [];
            var matched = new HashSet<(Guid, PolicySetting)>();

            foreach (var target in targets)
            {
                var entries = applicable
                    .Where(policy => Matches(policy, target))
                    .SelectMany(p => p.Settings.Select(v => new PolicyCandidate(p, v)))
                    .Where(c => Supports(target, PolicyField.For(c.Setting.Key)));

                foreach (var group in entries.GroupBy(c => c.Setting.Key))
                {
                    var field = PolicyField.For(group.Key);
                    var candidates = group.ToArray();

                    foreach (var c in candidates)
                    {
                        matched.Add((c.Policy.Id, group.Key));
                    }

                    var managed = candidates.Where(c => c.Policy.Mode != PolicyMode.MonitorOnly).ToArray();
                    var rank = managed.Length == 0 ? -1 : managed.Max(c => c.Policy.Priority);
                    var preferred = managed.Where(c => c.Policy.Priority == rank).ToArray();

                    PolicyValue? current = null;

                    foreach (var value in target.Values)
                    {
                        if (value.Key == group.Key)
                        {
                            current = value;
                        }
                    }

                    decisions.Add(new(pc.LinkId, target, field, current, candidates, preferred, Blocker(pc, target, field, preferred)));
                }
            }

            missing.AddRange(
                from policy in applicable
                let absent = policy.Settings
                    .Where(v => !matched.Contains((policy.Id, v.Key)))
                    .Select(v => PolicyField.For(v.Key).Label)
                    .ToArray()
                where absent.Length > 0
                select new PolicyCoverage(pc.LinkId, policy.Id, !pc.Permissions.HasFlag(FleetPermissions.Monitor) ? "Monitoring permission required" :
                    targets.Length == 0 ? "Awaiting agent inventory" : "No matching hardware · " + string.Join(", ", absent)));
        }

        return new([.. decisions], [.. missing]);
    }

    private static string? Blocker(FleetWorkstation pc, PolicyTarget target, PolicyField field, PolicyCandidate[] preferred)
    {
        if (!pc.Permissions.HasFlag(FleetPermissions.Monitor))
        {
            return "Monitoring permission required";
        }

        if (pc.Connection != FleetConnection.Connected || pc.Telemetry is null)
        {
            return "Awaiting live confirmation";
        }

        if (target.Unavailable)
        {
            return "Hardware unavailable";
        }

        if (target.Ambiguous)
        {
            return "Multiple local profiles";
        }

        if (preferred.Length == 0)
        {
            return null;
        }

        if (field.Area == PolicyArea.Reactions && target.GpuId is null)
        {
            return "Assign the GPU locally";
        }

        if (field.Key == PolicySetting.Safeguard && preferred.Any(c => c.Setting.Value == 1) && target.ApprovedAction is null)
        {
            return "One eligible, locally approved action required for this MSI output";
        }

        if (preferred.Any(c => c.Policy.Mode == PolicyMode.Enforced) && !pc.Permissions.HasFlag(FleetPermissions.EnforcePolicies))
        {
            return "Enforcement permission required";
        }

        if (!pc.Permissions.HasFlag(field.Permission))
        {
            return field.Permission switch
            {
                FleetPermissions.ConfigurePower => "Automatic power limit permission required",
                FleetPermissions.ConfigureShutdown => "Automatic shutdown permission required",
                FleetPermissions.ApprovedActions => "Approved actions permission required",
                FleetPermissions.EditProfiles => "Edit warning profiles permission required",
                _ => field.Area + " permission required"
            };
        }

        return null;
    }

    public static bool Supports(PolicyTarget target, PolicyField field) => field.Area switch
    {
        PolicyArea.Temperature => target.Plugin == "generic-nvidia",
        PolicyArea.Reactions when field.Key == PolicySetting.Safeguard => target.Plugin == "msi-psu",
        PolicyArea.Connector or PolicyArea.Reactions => target.Plugin is "wireview-pro2" or "asus-astral" or "msi-psu",
        _ => target.Plugin is null
    };

    private static bool Matches(FleetPolicy policy, PolicyTarget t)
    {
        if ((policy.GpuId is not null && t.GpuId != policy.GpuId)
            || (policy.DeviceId is not null && t.Device != policy.DeviceId)
            || (policy.Connector is not null && t.Connector != policy.Connector))
        {
            return false;
        }

        if (policy.Model is { } model && (t.Model is null || !MatchesModel(t.Model, model)))
        {
            return false;
        }

        return policy.Hardware switch
        {
            PolicyHardware.All => true,
            PolicyHardware.Astral => t.Astral,
            PolicyHardware.WireView => t.Plugin == "wireview-pro2",
            PolicyHardware.Msi => t.Plugin == "msi-psu",
            PolicyHardware.PerPin => t.Plugin is "wireview-pro2" or "asus-astral" or "msi-psu",
            _ => false
        };
    }

    private static bool MatchesModel(string name, string model)
    {
        var index = name.IndexOf(model, StringComparison.OrdinalIgnoreCase);
        var end = index + model.Length;

        return index >= 0 && (index == 0 || !char.IsLetterOrDigit(name[index - 1])) && (end == name.Length || !char.IsLetterOrDigit(name[end]));
    }
}
