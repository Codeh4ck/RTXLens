using System.Text.Json;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Fleet;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts;
using static RTXLens.Contracts.Fleet.PolicySetting;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetTelemetrySource
{
    internal static PolicyTarget[] PolicyTargets(StationInputs inputs, ApprovedSafeguard[] approved)
    {
        var targets = new List<PolicyTarget>();
        GenericNvidiaOptions? nvidia = null;

        if (inputs.Settings is { } config)
        {
            var monitoring = config.Monitoring;
            var warnings = config.Warnings.Defaults;

            List<PolicyValue> values =
            [
                new(StreamInterval, monitoring.StreamIntervalMs), new(LogDays, monitoring.EventLogRetentionDays),
                new(LogSize, monitoring.EventLogStorageMb), new(NotificationsEnabled, config.Warnings.NotificationsEnabled ? 1 : 0),
                new(NotifyOnStart, warnings.NotifyOnStart ? 1 : 0), new(Repeat, warnings.RepeatWhileActive ? 1 : 0),
                new(RepeatSeconds, warnings.RepeatIntervalSeconds), new(ClearSeconds, warnings.ClearAfterSeconds)
            ];

            foreach (var (id, settings) in config.Plugins)
            {
                PolicySetting? poll = id switch
                {
                    "generic-nvidia" => NvidiaPoll, "asus-astral" => AstralPoll,
                    "wireview-pro2" => WireViewPoll, "msi-psu" => MsiPoll, _ => null
                };

                if (poll.HasValue)
                {
                    values.Add(new(poll.Value, settings.PollIntervalMs));
                }

                if (id == "generic-nvidia")
                {
                    try
                    {
                        nvidia = settings.Options?.Deserialize(AppJsonContext.Default.GenericNvidiaOptions) ?? new();
                        values.Add(new(AllGpus, nvidia.PollingMode == GpuPollingMode.All ? 1 : 0));
                    }
                    catch (JsonException)
                    {
                    }
                }
            }

            targets.Add(new(null, null, null, null, "Workstation", null, false, [.. values]));
        }

        if (inputs.Overview is not { } overview)
        {
            return [.. targets];
        }

        var (standard, astralDefaults) = ConnectorWarningLimits.Defaults(inputs.Automatic);
        var cards = overview.Inventory.Devices.Where(d => d.PluginId == "generic-nvidia").ToArray();

        foreach (var gpu in cards)
        {
            var astral = gpu.AdditionalPlugins.Contains("asus-astral");
            var temperatures = new List<PolicyValue>();
            var profile = nvidia?.TemperatureOverrides.GetValueOrDefault(gpu.DeviceId);

            if ((profile is null ? nvidia?.CoreTemperatureWarningC : profile.CoreC) is { } core)
            {
                temperatures.Add(new(PolicySetting.Core, core));
            }

            if ((profile is null ? nvidia?.MemoryTemperatureWarningC : profile.MemoryC) is { } memory)
            {
                temperatures.Add(new(Memory, memory));
            }

            targets.Add(new(gpu.PluginId, gpu.HardwareId, null, gpu.HardwareId, overview.GpuName(gpu), gpu.Name, astral, [.. temperatures])
            {
                Owner = profile is null ? "Local GPU defaults" : "Local GPU override",
                Unavailable = gpu.HardwareId is null || gpu.PreviousHardwareId is not null || overview.Inventory.UnavailablePlugins.Contains(gpu.PluginId)
            });

            if (astral)
            {
                AddConnector(gpu, "asus-astral", null, gpu);
            }
        }

        foreach (var device in overview.Inventory.Devices.Where(d => d.PluginId is "wireview-pro2" or "msi-psu"))
        {
            var connectors = device.PluginId == "msi-psu" ? device.Connectors : new string?[] { null };

            foreach (var connector in connectors)
            {
                var gpu = overview.Resolve(device.PluginId, device.DeviceId, connector);
                if (cards.Length == 1 && (device.PluginId == "msi-psu" ? connector == inputs.AutomaticMsi : inputs.AutomaticWireView))
                {
                    gpu ??= cards[0];
                }

                AddConnector(device, device.PluginId, connector, gpu);
            }
        }

        return [.. targets.Take(512)];

        void AddConnector(HardwareDevice device, string plugin, string? connector, HardwareDevice? gpu)
        {
            var matches = inputs.Profiles
                .Where(p => p.Enabled && p.PluginId == plugin
                                      && (p.DeviceId is null || p.DeviceId == device.DeviceId)
                                      && (p.ConnectorId is null || p.ConnectorId == connector))
                .ToArray();

            if (plugin == MsiIdentity.Id && matches.Length > 1)
            {
                matches = [.. matches.Where(p => p.Id != MsiIdentity.Hardware.PinProfiles?.DefaultProfile?.Id)];
            }

            var active = matches.Length == 1 ? matches[0] : null;
            List<PolicyValue> values = [];

            if (active is not null && inputs.Settings?.InstalledPolicy is { } installed)
            {
                active = installed.ApplyConnector(active with { ConnectorId = connector }, device.DeviceId,
                    active.Limits ??
                    (plugin == "asus-astral" ? inputs.AstralDefaults?.GetValueOrDefault(device.DeviceId) ?? astralDefaults : standard));

                if (plugin == "msi-psu")
                {
                    values.Add(new(Safeguard, installed.Settings.Any(s => s.Field.Key == Safeguard
                                                                          && s.Address == device.DeviceId
                                                                          && s.Field.Target.Connector == connector &&
                                                                          Math.Abs(s.Effective - 1) < 0.001) ? 1 : 0));
                }
            }
            else if (active is not null && plugin == "msi-psu")
            {
                values.Add(new(Safeguard, 0));
            }

            if (active is not null)
            {
                var limits = active.Limits ?? (plugin == "asus-astral" ? inputs.AstralDefaults?.GetValueOrDefault(device.DeviceId) ?? astralDefaults : standard);

                values.AddRange([
                    new(Current, limits.OvercurrentAmperes), new(CurrentDelay, limits.OvercurrentMilliseconds),
                    new(Imbalance, limits.ImbalancePercentage), new(ImbalanceDelay, limits.ImbalanceMilliseconds),
                    new(ImbalanceStart, limits.ImbalanceActivationAmperes), new(LowVoltage, limits.LowPinVoltage),
                    new(HighVoltage, limits.HighPinVoltage)
                ]);

                values.Add(new(ReducePower, active.PowerReduction is null ? 0 : 1));
                values.Add(new(ShutdownEnabled, active.ShutdownAfterSeconds.HasValue ? 1 : 0));

                var applied = inputs.Settings?.InstalledPolicy;

                if (applied is not null)
                {
                    values.AddRange(
                        from setting in applied.Settings
                            .Where(s => s.ProfileId == active.Id && s.Address == device.DeviceId && s.Field.Target.Connector == connector && s.Field.Target.Plugin == plugin)
                        where (setting.Field.Key == ShutdownDelay && active.ShutdownAfterSeconds is null) || (setting.Field.Key is PowerWatts or AutoRestore && active.PowerReduction is null)
                        select new PolicyValue(setting.Field.Key, setting.Effective));
                }

                if (active.ShutdownAfterSeconds is { } seconds)
                {
                    values.Add(new(ShutdownDelay, seconds));
                }

                if (active.PowerReduction is { } power)
                {
                    values.Add(new(PowerWatts, power.TargetMilliwatts / 1000d));
                    values.Add(new(AutoRestore, power.AutoRestore ? 1 : 0));
                }
            }

            var name = plugin == "asus-astral"
                ? "ROG Astral · " + overview.GpuName(device)
                : device.Name + (connector is null ? " · " + device.DeviceId : $" · Connector {connector}");

            Guid? binding = null;
            string? action = null;

            if (plugin == "msi-psu" && int.TryParse(connector, out var output)
                                    && overview.Inventory.Devices.Count(d => d.PluginId == plugin) == 1
                                    && approved.Where(a => a.Connector == output).ToArray() is [var match])
            {
                binding = match.Id;
                action = match.Name + (match.Simulation ? " · Simulation" : "");
            }

            targets.Add(new(plugin, device.HardwareId, connector, gpu?.HardwareId, name, gpu?.Name, gpu?.AdditionalPlugins.Contains("asus-astral") == true, [.. values])
                {
                    ProfileId = active?.Id,
                    ApprovedBinding = binding,
                    ApprovedAction = action,
                    Owner = active?.Name,
                    Ambiguous = matches.Length > 1,
                    Unavailable = device.HardwareId is null
                                  || device.PreviousHardwareId is not null
                                  || gpu?.PreviousHardwareId is not null
                                  || overview.Inventory.UnavailablePlugins.Contains(plugin)
                });
        }
    }
}
