using System.Security.Cryptography;
using System.Text;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Warnings;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    internal static IEnumerable<(InstalledSetting Setting, WarningState Warning)> ActiveBindings(AgentPolicy policy, WarningState[] warnings)
    {
        foreach (var item in policy.Settings)
        {
            if (item.Field.Key != PolicySetting.Safeguard || item.Field.Target.Plugin != "msi-psu" ||
                item.Binding is null || Math.Abs(item.Effective - 1) > 0.001 || item.ProfileId is null)
            {
                continue;
            }

            var warning = warnings.FirstOrDefault(w => w is { Phase: WarningPhase.Active, PluginId: "msi-psu" }
                                                       && !w.TypeId.StartsWith("debug/", StringComparison.Ordinal)
                                                       && w.DeviceId == item.Address
                                                       && w.ProfileId == item.ProfileId
                                                       && w.ConnectorId == item.Field.Target.Connector
                                                       && w.EpisodeId.Length > 0);

            if (warning is not null)
            {
                yield return (item, warning);
            }
        }
    }

    internal async Task CheckApprovedReactionsAsync(AgentPolicy policy, CancellationToken token)
    {
        FleetPeer peer;
        using (_fleetStateLock.EnterScope())
        {
            if (!_options.AgentEnabled
                || State.Manager is not { Connection: FleetConnection.Connected } manager
                || manager.LinkId != policy.Link || _connection == FleetConnection.Rejected
                || !manager.Permissions.HasFlag(FleetPermissions.Monitor | FleetPermissions.ApprovedActions))
            {
                return;
            }

            peer = manager;
        }

        if (_telemetry.PolicyReadings is not { Warnings: { } warnings } frame
            || (DateTimeOffset.UtcNow - frame.Timestamp).TotalSeconds is < 0 or > 5)
        {
            return;
        }

        foreach (var (setting, warning) in ActiveBindings(policy, warnings.States))
        {
            if (setting.Binding is not { } binding
                || !peer.ApprovedBindings.Contains(binding)
                || (setting.Field.Mode == PolicyMode.Enforced &&
                    !peer.Permissions.HasFlag(FleetPermissions.EnforcePolicies)))
            {
                continue;
            }

            var inputs = _telemetry.Inputs();
            if (inputs.Settings?.InstalledPolicy != policy)
            {
                return;
            }

            var approved = _actions.Safeguards()
                .Where(a => peer.ApprovedBindings.Contains(a.Id))
                .ToArray();

            if (!FleetTelemetrySource.PolicyTargets(inputs, approved).Any(t => t is { Ambiguous: false, Unavailable: false }
                                                                               && t.ApprovedBinding == binding
                                                                               && t.ProfileId == setting.ProfileId
                                                                               && DeploymentTarget.From(t) == setting.Field.Target))
            {
                continue;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{binding:N}/{warning.EpisodeId}"));
            var id = new Guid(hash.AsSpan(0, 16));

            using (_fleetStateLock.EnterScope())
            {
                if (_receipts.Find(peer.LinkId, id).HasValue)
                {
                    continue;
                }
            }

            await ExecuteOnceAsync(peer, new(id, WorkstationAction.RunSafeguard) { Target = binding.ToString("N") },
                DateTimeOffset.UtcNow.AddSeconds(5), token);
        }
    }
}
