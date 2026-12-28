using System.Text.Json.Serialization;
using RTXLens.Contracts.Configuration;
using static RTXLens.Contracts.Fleet.PolicySetting;

namespace RTXLens.Contracts.Fleet;

public sealed record InstalledSetting(
    DeploymentField Field,
    string? Address,
    string? ProfileId,
    double? Original,
    double? LocalValue = null,
    bool Inherited = false,
    string? PollingMode = null,
    Guid? Binding = null)
{
    [JsonIgnore]
    public double Effective => LocalValue ?? Field.Value;
}

public sealed record AgentPolicy(
    Guid Link,
    string Manager,
    Guid Id,
    string Checksum,
    DateTimeOffset Applied,
    InstalledSetting[] Settings,
    InstalledSetting[] Previous,
    DeploymentField[] Changes,
    bool Restored = false)
{
    public AgentPolicyReport Report() => new(Id, Checksum, Applied, [.. Settings.Select(s => new ManagedSetting(s.Field, s.LocalValue))]);

    public DeviceWarningProfile ApplyConnector(DeviceWarningProfile profile, string device, ConnectorWarningLimits defaults)
    {
        var limits = profile.Limits ?? defaults;
        var power = profile.PowerReduction;
        var watts = power?.TargetMilliwatts;
        var restore = power?.AutoRestore ?? true;
        var reduce = power is not null;
        var shutdown = profile.ShutdownAfterSeconds.HasValue;
        var seconds = profile.ShutdownAfterSeconds;
        var changed = false;

        foreach (var item in Settings)
        {
            if (item.Address != device || item.ProfileId != profile.Id || profile.PluginId != item.Field.Target.Plugin
                || profile.ConnectorId != item.Field.Target.Connector)
            {
                continue;
            }

            var value = item.Effective;
            changed = true;

            switch (item.Field.Key)
            {
                case Current: limits = limits with { OvercurrentAmperes = value }; break;
                case CurrentDelay: limits = limits with { OvercurrentMilliseconds = (int)value }; break;
                case ImbalanceStart: limits = limits with { ImbalanceActivationAmperes = (int)value }; break;
                case Imbalance: limits = limits with { ImbalancePercentage = (int)value }; break;
                case ImbalanceDelay: limits = limits with { ImbalanceMilliseconds = (int)value }; break;
                case LowVoltage: limits = limits with { LowPinVoltage = value }; break;
                case HighVoltage: limits = limits with { HighPinVoltage = value }; break;
                case ReducePower: reduce = Math.Abs(value - 1) < 0.001; break;
                case PowerWatts: watts = checked((uint)Math.Round(value * 1000)); break;
                case AutoRestore: restore = Math.Abs(value - 1) < 0.001; break;
                case ShutdownEnabled: shutdown = Math.Abs(value - 1) < 0.001; break;
                case ShutdownDelay: seconds = (int)value; break;
            }
        }

        if (!changed)
        {
            return profile;
        }

        return profile with
        {
            Limits = limits, ShutdownAfterSeconds = shutdown ? seconds : null,
            PowerReduction = reduce && watts is { } limit ? new(power?.GpuId ?? GpuPowerReaction.AssociatedGpu, limit, restore) : null
        };
    }
}
