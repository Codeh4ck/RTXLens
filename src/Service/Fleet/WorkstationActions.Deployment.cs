using System.Security.Cryptography;
using System.Text;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Core.Configuration;
using RTXLens.Service.Configuration;
using static RTXLens.Contracts.Fleet.PolicySetting;
// ReSharper disable CompareOfFloatsByEqualityOperator

namespace RTXLens.Service.Fleet;

internal sealed partial class WorkstationActions
{
    internal async Task<DeploymentResult> ApplyDeploymentAsync(FleetPeer peer, WorkstationDeployment row, FleetTelemetrySource telemetry, CancellationToken token)
    {
        DeploymentResult Result(DeploymentStatus status, string message, string? challenge = null) =>
            new(row.Id, row.Checksum, status, message.Length <= 512 ? message : message[..512], challenge);

        var snapshot = configuration.Current;

        var installed = snapshot.Configuration.InstalledPolicy;
        try
        {
            if (peer.LinkId != row.LinkId
                || peer.Connection != FleetConnection.Connected
                || !peer.Permissions.HasFlag(FleetPermissions.Monitor)
                || row.Id == Guid.Empty || row.Changes is not { Length: > 0 and <= 512 }
                || row.Checksum != FleetNode.DeploymentChecksum(row.Changes))
            {
                throw new ArgumentException("Check enrollment and deployment contents.");
            }

            if (installed is not null && installed.Link != peer.LinkId && installed.Link != Guid.Empty)
            {
                throw new ArgumentException("Remove the previous manager's settings locally.");
            }

            if (installed?.Id == row.Id && installed.Checksum != row.Checksum)
            {
                throw new ArgumentException("Deployment ID was reused for different settings.");
            }

            if (installed?.Id == row.Id)
            {
                return Result(installed.Restored ? DeploymentStatus.RolledBack : DeploymentStatus.Applied, "Already confirmed on agent.");
            }

            if (row.RollbackOf is { } previous && (installed?.Id != previous || installed.Checksum != row.Checksum))
            {
                throw new ArgumentException("A newer deployment is in effect. Review current settings.");
            }

            var inputs = telemetry.Inputs() with { Settings = snapshot.Configuration };

            var approved = Safeguards()
                .Where(a => peer.ApprovedBindings.Contains(a.Id) &&
                            (a.Simulation || peer.Permissions.HasFlag(FleetPermissions.Shutdown | FleetPermissions.LimitPower)))
                .ToArray();

            var targets = FleetTelemetrySource.PolicyTargets(inputs, approved);
            var proposed = Prepare(peer, row, inputs, targets, approved);
            var risks = CheckReadings(row, proposed, inputs, telemetry.PolicyReadings, DateTimeOffset.UtcNow);

            if (risks.Count > 0)
            {
                var code = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Checksum + string.Join("|", risks))));
                if (row.Confirmation != code || row.ConfirmedAt is not { } consent || (DateTimeOffset.UtcNow - consent).TotalSeconds is < -5 or > 60)
                {
                    return Result(DeploymentStatus.Blocked, "Immediate protection risk · " + string.Join(" · ", risks), code);
                }
            }

            if (configuration is not RuntimeConfigurationService runtimeConfiguration)
            {
                throw new ArgumentException("Agent configuration unavailable.");
            }

            var applied = await runtimeConfiguration.UpdateDeploymentAsync(config =>
            {
                token.ThrowIfCancellationRequested();

                if (row.RollbackOf.HasValue)
                {
                    config = Restore(config, installed!, false);
                }
                else
                {
                    config = proposed.Settings
                        .Where(x => row.Changes.Contains(x.Field)).Aggregate(config, (current, item) => PolicyConfiguration.Write(current, item));
                }

                return config with { InstalledPolicy = proposed };
            }, token, snapshot.Version);

            if (applied.Configuration.InstalledPolicy?.Id != row.Id)
            {
                return Result(DeploymentStatus.RecoveryFailed, "Could not confirm the runtime configuration.");
            }

            return Result(row.RollbackOf.HasValue ? DeploymentStatus.RolledBack : DeploymentStatus.Applied,
                row.RollbackOf.HasValue ? "Previous settings restored" : "Agent validated and applied the settings");
        }
        catch (Exception ex) when (ex is ArgumentException or ConfigurationConflictException or KeyNotFoundException)
        {
            return Result(DeploymentStatus.Blocked, ex is KeyNotFoundException ? "A required plugin is missing." : ex.Message);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogError(error, "Deployment {Id} failed", row.Id);

            return Result(error is AggregateException ? DeploymentStatus.RecoveryFailed : DeploymentStatus.Failed,
                error is AggregateException ? "Recovery requires local review." : "Activation failed. Check the agent event log.");
        }
    }

    private AgentPolicy Prepare(FleetPeer peer, WorkstationDeployment row, FleetTelemetrySource.StationInputs inputs, PolicyTarget[] targets, ApprovedSafeguard[] approved)
    {
        var config = inputs.Settings!;
        var installed = config.InstalledPolicy;
        var original = installed?.Settings ?? [];
        var next = original.ToList();
        var devices = inputs.Overview?.Inventory.Devices ?? [];
        var seen = new HashSet<(DeploymentTarget, PolicySetting)>();

        foreach (var field in row.Changes)
        {
            if (field is not { Policy.Length: > 0 and <= 512 }
                || !Enum.IsDefined(field.Key)
                || !Enum.IsDefined(field.Mode)
                || field.Mode == PolicyMode.MonitorOnly
                || (field.CanOverride && field.Mode != PolicyMode.Managed)
                || !seen.Add((field.Target, field.Key)))
            {
                throw new ArgumentException("Invalid or duplicate deployment field.");
            }

            var descriptor = PolicyField.For(field.Key);

            if (!descriptor.Valid(field.Value)
                || !peer.Permissions.HasFlag(descriptor.Permission)
                || (field.Mode == PolicyMode.Enforced && !peer.Permissions.HasFlag(FleetPermissions.EnforcePolicies)))
            {
                throw new ArgumentException($"Permission or value rejected · {descriptor.Label}");
            }

            if (targets.Where(t => DeploymentTarget.From(t) == field.Target).ToArray() is not [var target]
                || target.Ambiguous || target.Unavailable || !FleetPolicyPreview.Supports(target, descriptor))
            {
                throw new ArgumentException("Hardware, association or warning profile changed.");
            }

            if (target.ProfileId != field.ProfileId || (descriptor.Area is PolicyArea.Connector or PolicyArea.Reactions && target.ProfileId is null))
            {
                throw new ArgumentException("Review the current local warning profile.");
            }

            var before = target.Values.Where(v => v.Key == field.Key).Select(v => (double?)v.Value).SingleOrDefault();
            var old = original.FirstOrDefault(x => x.Field.Target == field.Target && x.Field.Key == field.Key);

            if (row.RollbackOf.HasValue)
            {
                if (installed is null || !installed.Changes.SequenceEqual(row.Changes))
                {
                    throw new ArgumentException("The saved deployment changed.");
                }

                var prior = installed.Previous.FirstOrDefault(x => x.Field.Target == field.Target && x.Field.Key == field.Key);

                if ((prior?.Field.Mode == PolicyMode.Enforced && !peer.Permissions.HasFlag(FleetPermissions.EnforcePolicies))
                    || (prior?.Binding is { } bindingId && bindingId != target.ApprovedBinding) || target.ProfileId != field.ProfileId)
                {
                    throw new ArgumentException("Previous protection is no longer authorized.");
                }

                if (old is null || (old.LocalValue.HasValue && old.LocalValue != prior?.LocalValue) || before != old.Effective)
                {
                    throw new ArgumentException("Local settings changed after deployment. Review before restoring.");
                }

                next.Remove(old);

                if (prior is not null)
                {
                    next.Add(prior);
                }

                continue;
            }

            if (field.Key is LowVoltage or HighVoltage && target.Plugin == "msi-psu")
            {
                throw new ArgumentException("MSI PSU outputs do not report per-pin voltage.");
            }

            if (descriptor.Machine && before is null)
            {
                throw new ArgumentException($"Missing local setting · {descriptor.Label}");
            }

            if (before != field.Before)
            {
                throw new ArgumentException($"{descriptor.Label} changed. Review live values again.");
            }

            var address = devices
                .FirstOrDefault(d => d.HardwareId == target.Device && d.PluginId == (target.Plugin == "asus-astral"
                    ? "generic-nvidia"
                    : target.Plugin))?.DeviceId;

            string? profileId = null;
            Guid? binding = null;

            if (descriptor.Area is PolicyArea.Connector or PolicyArea.Reactions)
            {
                var matches = inputs.Profiles
                    .Where(p => p.Enabled && p.PluginId == target.Plugin
                                          && (p.DeviceId is null || p.DeviceId == address) && (p.ConnectorId is null || p.ConnectorId == target.Connector))
                    .ToArray();

                if (matches.Length > 1 && target.Plugin == "msi-psu")
                {
                    matches = [.. matches.Where(p => p.Id != "automatic-msi")];
                }

                if (matches is not [var active] || active.Id != field.ProfileId)
                {
                    throw new ArgumentException("Select one enabled local warning profile for this connector.");
                }

                profileId = active.Id;
                if (descriptor.Area == PolicyArea.Reactions && target.GpuId is null)
                {
                    throw new ArgumentException("Assign the GPU locally.");
                }

                if (field is { Key: Safeguard, Value: 1 })
                {
                    if (field.Binding is null || field.Binding != target.ApprovedBinding || target.ApprovedAction is null || approved.Where(a => a.Connector.ToString() == target.Connector).ToArray() is not [var action])
                    {
                        throw new ArgumentException("Approve one local Safeguard+ action for this output.");
                    }

                    binding = action.Id;
                }

                switch (field.Key)
                {
                    case PowerWatts or AutoRestore when active.PowerReduction is null
                                                        && !row.Changes.Any(f => f.Target == field.Target && f is { Key: ReducePower, Value: 1 })
                                                        && !target.Values.Any(v => v is { Key: ReducePower, Value: 1 }):
                        throw new ArgumentException("Enable GPU power reduction before configuring its limit or restore behavior.");
                    case ShutdownDelay when active.ShutdownAfterSeconds is null
                                            && !row.Changes.Any(f => f.Target == field.Target && f is { Key: ShutdownEnabled, Value: 1 })
                                            && !target.Values.Any(v => v is { Key: ShutdownEnabled, Value: 1 }):
                        throw new ArgumentException("Enable shutdown before configuring the delay.");
                    case PowerWatts:
                        {
                            var gpu = devices.Single(d => d.HardwareId == target.GpuId && d.PluginId == "generic-nvidia");
                            var range = power.Targets().SingleOrDefault(g => g.Id == gpu.DeviceId);

                            if (range is null || field.Value * 1000 < range.Minimum || field.Value * 1000 > range.Maximum
                                || (active.PowerReduction is { GpuId: var id } && id != GpuPowerReaction.AssociatedGpu && id != gpu.DeviceId))
                            {
                                throw new ArgumentException("Requested GPU power is outside the associated GPU's driver range.");
                            }

                            break;
                        }
                }
            }

            if (field is { Value: 1, Key: ReducePower or ShutdownEnabled }
                && !row.Changes.Any(f => f.Target == field.Target && f.Key == (field.Key == ReducePower ? PowerWatts : ShutdownDelay)))
            {
                throw new ArgumentException("Specify the reaction limit or delay in the same deployment.");
            }

            next.RemoveAll(x => x.Field.Key == field.Key && x.Field.Target == field.Target);

            var inherited = old?.Inherited ?? (target.Plugin == "generic-nvidia" && !PolicyConfiguration.Nvidia(config).TemperatureOverrides.ContainsKey(address!));

            next.Add(new(field, address, profileId, old is null ? before : old.Original,
                field.CanOverride && old?.Field.CanOverride == true ? old.LocalValue : null, inherited,
                old?.PollingMode ?? (field.Key == AllGpus ? PolicyConfiguration.Nvidia(config).PollingMode.ToString() : null), binding));
        }

        if (next.Count > 512)
        {
            throw new ArgumentException("Too many managed settings on this workstation.");
        }

        return new(peer.LinkId, peer.Name, row.Id, row.Checksum, DateTimeOffset.UtcNow,
            [.. next], row.RollbackOf.HasValue ? [] : original, row.Changes, row.RollbackOf.HasValue);
    }

    private static ServiceConfiguration Restore(ServiceConfiguration config, AgentPolicy installed, bool all)
    {
        foreach (var item in installed.Settings)
        {
            if (!all && !installed.Changes.Contains(item.Field))
            {
                continue;
            }

            var prior = all ? null : installed.Previous.FirstOrDefault(s => s.Field.Target == item.Field.Target && s.Field.Key == item.Field.Key);
            config = PolicyConfiguration.Write(config, prior ?? item, restore: prior is null);
        }

        return config;
    }
}
