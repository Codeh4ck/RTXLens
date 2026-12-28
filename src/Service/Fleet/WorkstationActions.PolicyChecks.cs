using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Service.Configuration;
using static RTXLens.Contracts.Fleet.PolicySetting;

namespace RTXLens.Service.Fleet;

internal sealed partial class WorkstationActions
{
    internal static List<string> CheckReadings(WorkstationDeployment row, AgentPolicy proposed, FleetTelemetrySource.StationInputs inputs, SensorSnapshot? sample, DateTimeOffset now)
    {
        var risks = new List<string>();
        var config = inputs.Settings!;
        var (standard, astral) = ConnectorWarningLimits.Defaults(inputs.Automatic);

        foreach (var group in row.Changes.GroupBy(f => f.Target))
        {
            var target = group.Key;
            if (target.Plugin is null)
            {
                continue;
            }

            if (sample is null || (now - sample.Timestamp).TotalSeconds is < 0 or > 5)
            {
                throw new ArgumentException("Waiting for fresh hardware readings.");
            }

            if (!config.Plugins.TryGetValue(target.Plugin, out var plugin) || !plugin.Enabled)
            {
                throw new ArgumentException("Enable the target plugin first.");
            }

            var device = inputs.Overview!.Inventory.Devices.Single(d => d.HardwareId == target.Device &&
                                                                        d.PluginId == (target.Plugin == "asus-astral"
                                                                            ? "generic-nvidia"
                                                                            : target.Plugin));

            var readings = sample.AllSensors().Where(r => r.Identity.PluginId == target.Plugin
                                                          && r.Identity.DeviceId == device.DeviceId
                                                          && r.Identity.ConnectorId == target.Connector
                                                          && r is { Quality: ReadingQuality.Valid, Value: { } v }
                                                          && double.IsFinite(v)
                                                          && r.ObservedAt <= now
                                                          && (now - r.ObservedAt).TotalMilliseconds <= Math.Min(5000, plugin.StaleAfterMs))
                .ToArray();

            if (target.Plugin == "generic-nvidia")
            {
                risks.AddRange(
                    from f in @group
                    let component = f.Key == PolicySetting.Core ? SensorComponent.GpuCore : SensorComponent.GpuMemory
                    let reading = readings.FirstOrDefault(r => r.Identity.Component == component && r.Identity.Metric == SensorMetric.Temperature)
                        ?.Value ?? throw new ArgumentException("Missing GPU temperature reading.")
                    let limit = proposed.Settings.FirstOrDefault(s => s.Field.Target == target && s.Field.Key == f.Key)?.Effective ?? f.Before
                    where reading >= limit
                    select $"{device.Name} · {PolicyField.For(f.Key).Label} ≥ {limit} °C");

                continue;
            }

            if (inputs.ShutdownTicks != 0 || inputs.Limits.Length != 0
                                          || sample.Warnings?.States.Any(w => w.PluginId == target.Plugin
                                                                              && w.DeviceId == device.DeviceId
                                                                              && w.ConnectorId == target.Connector) == true)
            {
                throw new ArgumentException("Active connector protection. Wait for it to clear before changing this profile.");
            }

            var profileId = proposed.Settings.FirstOrDefault(s => s.Field.Target == target)?.ProfileId ??
                            config.InstalledPolicy?.Settings.FirstOrDefault(s => s.Field.Target == target)?.ProfileId;

            var original = inputs.Profiles.Single(p => p.Id == profileId);
            var defaults = original.Limits ?? (target.Plugin == "asus-astral" ? inputs.AstralDefaults?.GetValueOrDefault(device.DeviceId) ?? astral : standard);
            var profile = proposed.ApplyConnector(original with { ConnectorId = target.Connector }, device.DeviceId, defaults);
            var limits = profile.Limits ?? defaults;

            if (!profile.IsValid())
            {
                throw new ArgumentException("The resulting profile is invalid.");
            }

            var pins = readings
                .Where(r => r.Identity.Channel is >= 1 and <= 6 &&
                                           r.Identity.Component is SensorComponent.GpuPin or SensorComponent.PsuPin)
                .DistinctBy(r => (r.Identity.Channel, r.Identity.Metric))
                .ToArray();

            var currents = pins
                .Where(r => r.Identity.Metric == SensorMetric.Current)
                .Select(r => r.Value!.Value)
                .ToArray();

            var volts = pins
                .Where(r => r.Identity.Metric == SensorMetric.Voltage && r.Value > 0)
                .Select(r => r.Value!.Value)
                .ToArray();

            if (currents.Length != 6 || (target.Plugin != "msi-psu" && volts.Length != 6))
            {
                throw new ArgumentException("Missing or stale pin readings.");
            }

            var previousRisks = risks.Count;
            var high = currents.Max();
            var low = currents.Min();
            var name = group.First().Name;

            if (high + 0.000001 >= limits.OvercurrentAmperes)
            {
                risks.Add($"{name} · Pin current ≥ {limits.OvercurrentAmperes} A");
            }

            if (high >= limits.ImbalanceActivationAmperes && 200 * (high - low) / (high + low) >= limits.ImbalancePercentage)
            {
                risks.Add($"{name} · Current imbalance ≥ {limits.ImbalancePercentage}%");
            }

            if (volts.Any(v => v <= limits.LowPinVoltage || v >= limits.HighPinVoltage))
            {
                risks.Add($"{name} · Pin voltage outside limits");
            }

            if (risks.Count > previousRisks)
            {
                if (profile.PowerReduction is { } power)
                {
                    risks.Add($"Limit GPU to {power.TargetMilliwatts / 1000d} W");
                }

                if (profile.ShutdownAfterSeconds is { } delay)
                {
                    risks.Add($"Shut down this PC after {delay} s");
                }

                if (proposed.Settings.Any(s => s.Field.Target == target && s.Binding.HasValue))
                {
                    risks.Add("Run Safeguard+");
                }
            }
        }

        return risks;
    }

    public async Task EditLocalSettingAsync(FleetTelemetrySource telemetry, Guid link, LocalPolicyEdit edit, CancellationToken token)
    {
        var current = configuration.Current;
        if (current.Configuration.InstalledPolicy is not { } installed || installed.Link != link || installed.Id != edit.DeploymentId)
        {
            throw new ArgumentException("Refresh managed settings.");
        }

        var items = installed.Settings.ToArray();
        var index = Array.FindIndex(items, x => x.Field.Target == edit.Target && x.Field.Key == edit.Key);

        if (index < 0 || (!items[index].Field.CanOverride && items[index].Field.Mode != PolicyMode.CopyOnce)
                      || (edit.Value.HasValue && !PolicyField.For(edit.Key).Valid(edit.Value.Value)))
        {
            throw new ArgumentException("This change is not permitted.");
        }

        var item = items[index] with { LocalValue = edit.Value };
        var inputs = telemetry.Inputs();

        switch (item.Field.Key)
        {
            case PowerWatts:
                {
                    var gpu = inputs.Overview?.Inventory.Devices.FirstOrDefault(d =>
                        d.HardwareId == edit.Target.Gpu && d.PluginId == "generic-nvidia");

                    if (gpu is null || !power.Targets().Any(g => g.Id == gpu.DeviceId && item.Effective * 1000 >= g.Minimum &&
                                                                 item.Effective * 1000 <= g.Maximum))
                    {
                        throw new ArgumentException("Check the GPU power range.");
                    }

                    break;
                }
            case Safeguard when Math.Abs(item.Effective - 1) < 0.001 && item.Binding is null:
                throw new ArgumentException("An approved binding is required.");
        }

        items[index] = item;
        var proposed = installed with { Settings = items, Applied = DateTimeOffset.UtcNow };
        var now = DateTimeOffset.UtcNow;

        var change = new WorkstationDeployment(installed.Id, link, "", "", now, now, [item.Field],
            installed.Checksum, DeploymentStatus.Pending, "");

        if (CheckReadings(change, proposed, inputs, telemetry.PolicyReadings, now).Count > 0)
        {
            throw new ArgumentException("Local change would activate protection. Check the readings first.");
        }

        await ((RuntimeConfigurationService)configuration).UpdateDeploymentAsync(config =>
        {
            config = PolicyConfiguration.Write(config, item);
            return config with { InstalledPolicy = proposed };
        }, token, current.Version);
    }

    public async Task ReleaseSettingsAsync(Guid link, bool restore, CancellationToken token)
    {
        var current = configuration.Current;
        if (current.Configuration.InstalledPolicy is not { } installed || installed.Link != link)
        {
            return;
        }

        await ((RuntimeConfigurationService)configuration).UpdateDeploymentAsync(config =>
        {
            if (restore)
            {
                config = Restore(config, installed, true);
            }

            var retained = installed.Settings
                .Where(s => s.ProfileId is not null && s.Field.Key != Safeguard)
                .Select(s => s with { Field = s.Field with { Mode = PolicyMode.CopyOnce, CanOverride = false }, Binding = null })
                .ToArray();

            return config with
            {
                InstalledPolicy = restore || retained.Length == 0
                    ? null
                    : installed with
                    {
                        Link = Guid.Empty,
                        Manager = "",
                        Settings = retained,
                        Previous = [],
                        Changes = []
                    }
            };

        }, token, current.Version);
    }
}
