using System.Text.Json;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using static RTXLens.Contracts.Fleet.PolicySetting;
// ReSharper disable CompareOfFloatsByEqualityOperator

namespace RTXLens.Service.Fleet;

internal static class PolicyConfiguration
{
    internal static GenericNvidiaOptions Nvidia(ServiceConfiguration config) =>
        config.Plugins["generic-nvidia"].Options?.Deserialize(AppJsonContext.Default.GenericNvidiaOptions) ?? new();

    internal static double? Read(ServiceConfiguration config, InstalledSetting setting)
    {
        if (setting.Field.Target.Plugin == "generic-nvidia")
        {
            var options = Nvidia(config);
            var profile = options.TemperatureOverrides.GetValueOrDefault(setting.Address!);

            return setting.Field.Key == PolicySetting.Core
                ? profile is null ? options.CoreTemperatureWarningC : profile.CoreC
                : profile is null ? options.MemoryTemperatureWarningC : profile.MemoryC;
        }

        var policy = config.Warnings.Defaults;
        return setting.Field.Key switch
        {
            StreamInterval => config.Monitoring.StreamIntervalMs,
            LogDays => config.Monitoring.EventLogRetentionDays,
            LogSize => config.Monitoring.EventLogStorageMb,
            NotificationsEnabled => config.Warnings.NotificationsEnabled ? 1 : 0,
            NotifyOnStart => policy.NotifyOnStart ? 1 : 0,
            Repeat => policy.RepeatWhileActive ? 1 : 0,
            RepeatSeconds => policy.RepeatIntervalSeconds,
            ClearSeconds => policy.ClearAfterSeconds,
            AllGpus => Nvidia(config).PollingMode == GpuPollingMode.All ? 1 : 0,
            NvidiaPoll or WireViewPoll or AstralPoll or MsiPoll => config.Plugins[PollPlugin(setting.Field.Key)].PollIntervalMs,
            _ => setting.Effective
        };
    }

    private static string PollPlugin(PolicySetting key) => key switch
    {
        NvidiaPoll => "generic-nvidia", WireViewPoll => "wireview-pro2",
        AstralPoll => "asus-astral", MsiPoll => "msi-psu", _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    internal static ServiceConfiguration Write(ServiceConfiguration config, InstalledSetting setting, bool restore = false)
    {
        var key = setting.Field.Key;
        var value = restore ? setting.Original : setting.Effective;
        var integer = (int)(value ?? 0);
        var flag = value == 1;
        var warnings = config.Warnings;
        var defaults = warnings.Defaults;

        switch (key)
        {
            case StreamInterval: config.Monitoring.StreamIntervalMs = integer;
                break;
            case LogDays: config.Monitoring.EventLogRetentionDays = integer;
                break;
            case LogSize: config.Monitoring.EventLogStorageMb = integer;
                break;
            case NvidiaPoll or WireViewPoll or AstralPoll or MsiPoll:
                var id = PollPlugin(key);
                config.Plugins[id] = config.Plugins[id] with { PollIntervalMs = integer };

                break;
            case PolicySetting.Core or Memory or AllGpus:
                var nvidia = Nvidia(config);

                if (key == AllGpus)
                {
                    var mode = restore && Enum.TryParse<GpuPollingMode>(setting.PollingMode, out var saved)
                        ? saved
                        : flag
                            ? GpuPollingMode.All
                            : nvidia.PollingMode == GpuPollingMode.All
                                ? GpuPollingMode.Selected
                                : nvidia.PollingMode;

                    nvidia = nvidia with { PollingMode = mode };
                }
                else
                {
                    var address = setting.Address!;

                    var p = nvidia.TemperatureOverrides.GetValueOrDefault(address)
                            ?? new GpuTemperatureProfile(nvidia.CoreTemperatureWarningC, nvidia.MemoryTemperatureWarningC);

                    p = key == PolicySetting.Core ? p with { CoreC = value } : p with { MemoryC = value };

                    if (restore && setting.Inherited && p.Notifications is null && p.CoreC == nvidia.CoreTemperatureWarningC && p.MemoryC == nvidia.MemoryTemperatureWarningC)
                    {
                        nvidia.TemperatureOverrides.Remove(address);
                    }
                    else
                    {
                        nvidia.TemperatureOverrides[address] = p;
                    }
                }

                nvidia.Validate();

                config.Plugins["generic-nvidia"] = config.Plugins["generic-nvidia"] with
                {
                    Options = JsonSerializer.SerializeToElement(nvidia, AppJsonContext.Default.GenericNvidiaOptions)
                };

                break;
            case NotificationsEnabled:
                return config with { Warnings = warnings with { NotificationsEnabled = flag } };
            case NotifyOnStart:
                return WithDefaults(defaults with { NotifyOnStart = flag });
            case Repeat:
                return WithDefaults(defaults with { RepeatWhileActive = flag });
            case RepeatSeconds:
                return WithDefaults(defaults with { RepeatIntervalSeconds = integer });
            case ClearSeconds:
                return WithDefaults(defaults with { ClearAfterSeconds = integer });
        }
        return config;

        ServiceConfiguration WithDefaults(RTXLens.Contracts.Warnings.WarningPolicy policy) => config with { Warnings = warnings with { Defaults = policy } };
    }

    internal static ServiceConfiguration Protect(ServiceConfiguration previous, ServiceConfiguration candidate, bool fromDisk)
    {
        if (previous.InstalledPolicy is not { } installed)
        {
            return candidate with { InstalledPolicy = null };
        }

        var settings = installed.Settings.ToArray();

        for (var i = 0; i < settings.Length; i++)
        {
            var setting = settings[i];
            var field = setting.Field;
            var value = Read(candidate, setting);

            if (value == setting.Effective)
            {
                continue;
            }

            if (field.Mode == PolicyMode.CopyOnce || field.CanOverride)
            {
                if (value is { } v && PolicyField.For(field.Key).Valid(v))
                {
                    settings[i] = setting with { LocalValue = v == field.Value ? null : v };
                    continue;
                }
            }

            if (!fromDisk)
            {
                throw new ArgumentException($"{PolicyField.For(field.Key).Label} is managed by {installed.Manager}.");
            }

            candidate = Write(candidate, setting);
        }

        return candidate with { InstalledPolicy = installed with { Settings = settings } };
    }
}
