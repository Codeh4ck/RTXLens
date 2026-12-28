using RTXLens.Core.Plugins;
using System.Text.Json;
using JetBrains.Annotations;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Sensors;
using RTXLens.Core.Diagnostics;

namespace RTXLens.Service.Configuration;

internal sealed class DeviceWarningProfileStore(HardwareCatalog hardware, SettingsProfileStore settings, ILogger<DeviceWarningProfileStore> logger,
    RuntimeConfigurationService? runtimeConfiguration = null)
{
    private const int MaximumProfiles = 48;

    private static readonly AppJsonContext InputJson = new(new JsonSerializerOptions(AppJsonContext.Default.Options)
    {
        PropertyNameCaseInsensitive = true
    });

    private readonly Lock _warningProfilesLock = new();

    private DeviceWarningProfile[]? _profiles;
    private WarningProfileTarget[] _targets = [];

    private string PathOnDisk => Path.Combine(settings.DirectoryPath, "device-warnings.json");

    public DeviceWarningProfileCatalog Catalog(SettingsProfile? automatic, ServiceConfiguration configuration)
    {
        using (_warningProfilesLock.EnterScope())
        {
            var defaults = automatic?.GpuModel == "5080" ? SettingsProfile.Rtx5080 : SettingsProfile.Rtx5090;

            var profiles = Load()
                .Where(profile => hardware.Find(profile.PluginId)?.PinProfiles is not { Connectors.Length: > 0 } support
                                  || support.DefaultProfile?.Id != profile.Id
                                  || _targets.Any(target => target.PluginId == profile.PluginId && (profile.DeviceId is null || target.DeviceId == profile.DeviceId)));

            return new(
                [.. profiles],
                [.. _targets],
                ConnectorWarningLimits.From(defaults),
                ConnectorWarningLimits.From(automatic ?? defaults),
                defaults.GpuModel,
                configuration.Warnings.Defaults
            )
            {
                Sources = hardware.PinSources()
            };
        }
    }

    public DeviceWarningProfile[] PowerReactionProfiles()
    {
        using (_warningProfilesLock.EnterScope())
        {
            return [.. Load().Where(profile => profile is { Enabled: true, PowerReduction: not null })];
        }
    }

    public void Evaluate(SensorSnapshot snapshot, [InstantHandle] Action<DeviceWarningProfile[]> evaluate)
    {
        using (_warningProfilesLock.EnterScope())
        {
            var reporting = snapshot.Plugins
                .Where(plugin => plugin.State == PluginState.Ready)
                .Select(plugin => plugin.PluginId)
                .ToHashSet(StringComparer.Ordinal);

            _targets =
            [
                .. snapshot.AllSensors()
                    .Select(sensor => sensor.Identity)
                    .Where(identity => reporting.Contains(identity.PluginId) && hardware.Find(identity.PluginId)?.PinProfiles?.Component == identity.Component)
                    .Select(identity => new WarningProfileTarget(identity.PluginId, identity.DeviceId, identity.DeviceId))
                    .Distinct()
                    .OrderBy(target => target.DeviceId, StringComparer.Ordinal)
            ];

            evaluate(Load());
        }
    }

    public void Save(DeviceWarningProfile profile)
    {
        if (!ValidTarget(profile))
        {
            throw new ArgumentException("Check the source, thresholds, notification policy, and shutdown delay.");
        }

        using (_warningProfilesLock.EnterScope())
        {
            var profiles = Load().ToList();
            var index = profiles.FindIndex(existing => existing.Id == profile.Id);

            if (index >= 0)
            {
                profiles[index] = profile;
            }
            else if (profiles.Count < MaximumProfiles)
            {
                profiles.Add(profile);
            }
            else
            {
                throw new ArgumentException($"Up to {MaximumProfiles} warning profiles can be saved.");
            }

            Write([.. profiles]);

            logger.LogActivity(LogLevel.Information, "protection.profile-saved", "Configuration", "Device warning profile saved.", profile.Name);
        }
    }

    public static RemoteWarningProfile ForManager(DeviceWarningProfile profile) =>
        new(profile.Id, profile.Name, profile.PluginId, profile.DeviceId, profile.ConnectorId, profile.Enabled, profile.Limits,
            profile.PowerReduction is not null || profile.ShutdownAfterSeconds is not null);

    public void SaveFromManager(RemoteWarningProfile draft, RemoteWarningProfile? original)
    {
        using (_warningProfilesLock.EnterScope())
        {
            var current = Load().SingleOrDefault(item => item.Id == draft.Id);

            if (draft.LocalOnly || original?.LocalOnly == true ||
                (current is null ? original is not null || !Guid.TryParseExact(draft.Id, "N", out _) : ForManager(current) != original))
            {
                throw new ArgumentException("Profile changed or controls a local power or shutdown reaction. Refresh first.");
            }

            if (!_targets.Any(item => item.PluginId == draft.PluginId && (draft.DeviceId is null || item.DeviceId == draft.DeviceId))
                || string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Any(char.IsControl))
            {
                throw new ArgumentException("Enter a profile name and select a reporting source.");
            }

            Save((current ?? new DeviceWarningProfile { Id = draft.Id }) with
            {
                Name = draft.Name,
                Enabled = draft.Enabled,
                PluginId = draft.PluginId,
                DeviceId = draft.DeviceId,
                ConnectorId = draft.ConnectorId,
                Limits = draft.Limits
            });
        }
    }

    public void Delete(string id)
    {
        using (_warningProfilesLock.EnterScope())
        {
            var profiles = Load();
            var removed = profiles.FirstOrDefault(profile => profile.Id == id);

            if (removed is null)
            {
                throw new KeyNotFoundException("Warning profile not found.");
            }

            Write([.. profiles.Where(profile => profile.Id != id)]);

            logger.LogActivity(LogLevel.Information, "protection.profile-deleted", "Configuration", "Device warning profile deleted.", removed.Name);
        }
    }

    private DeviceWarningProfile[] Load()
    {
        if (_profiles is not null)
        {
            return _profiles;
        }

        try
        {
            if (!File.Exists(PathOnDisk))
            {
                return _profiles = [.. hardware.DefaultProfiles];
            }

            using var document = JsonDocument.Parse(File.ReadAllText(PathOnDisk));

            var legacy = document.RootElement.ValueKind == JsonValueKind.Array;

            var entries = legacy
                ? document.RootElement
                : document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("profiles", out var profiles)
                    ? profiles
                    : default;

            var saved = entries.ValueKind == JsonValueKind.Array ? entries.EnumerateArray().Select(ReadProfile).ToArray() : null;

            if (saved is { Length: <= MaximumProfiles } && saved.All(profile => profile.IsValid() && (hardware.Find(profile.PluginId) is null || ValidTarget(profile))) &&
                saved.Select(profile => profile.Id).Distinct(StringComparer.Ordinal).Count() == saved.Length)
            {
                return _profiles = legacy
                    ? [.. saved, .. hardware.DefaultProfiles.Where(profile => profile.Id != hardware.LegacyProfileDefaults?.Id
                        && saved.All(existing => existing.Id != profile.Id)).Take(MaximumProfiles - saved.Length)]
                    : saved;
            }

            logger.LogActivity(LogLevel.Warning, "protection.profiles-invalid", "Configuration", "The service ignored invalid device warning profiles.", eventViewer: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogActivity(LogLevel.Error, "protection.profiles-read-failed", "Configuration", "Could not load device warning profiles.", eventViewer: true, exception: error);
        }

        return _profiles = [];
    }

    private bool ValidTarget(DeviceWarningProfile profile) =>
        profile.IsValid() && hardware.Find(profile.PluginId)?.PinProfiles is { } support
        && support.AcceptsConnector(profile.ConnectorId)
        && (Guid.TryParseExact(profile.Id, "N", out _) || support.DefaultProfile?.Id == profile.Id);

    public DeviceWarningProfile ReadProfile(JsonElement element)
    {
        var profile = element.Deserialize(InputJson.DeviceWarningProfile) ?? throw new JsonException("Empty warning profile.");
        var original = hardware.LegacyProfileDefaults;

        if (original is null)
        {
            return profile;
        }

        return profile with
        {
            PluginId = Has("pluginId") ? profile.PluginId : original.PluginId,
            Name = Has("name") ? profile.Name : original.Name,
            Id = Has("id") ? profile.Id : original.Id
        };

        bool Has(string name) => element.EnumerateObject().Any(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private void Write(DeviceWarningProfile[] profiles)
    {
        if (runtimeConfiguration?.Current.Configuration.InstalledPolicy is { } installed && installed.Link != Guid.Empty)
        {
            foreach (var item in installed.Settings.Where(s => s.ProfileId is not null))
            {
                var target = item.Field.Target;
                var current = Load().Where(Matches).Select(p => p.Id);

                if (!profiles.Where(Matches).Select(p => p.Id).SequenceEqual(current))
                {
                    throw new ArgumentException($"This connector is managed by {installed.Manager}. Review Fleet settings first.");
                }

                continue;

                bool Matches(DeviceWarningProfile p) => p.Enabled
                                                        && p.PluginId == target.Plugin
                                                        && (p.DeviceId is null || p.DeviceId == item.Address)
                                                        && (p.ConnectorId is null || p.ConnectorId == target.Connector);
            }
        }

        Directory.CreateDirectory(settings.DirectoryPath);

        var json = JsonSerializer.Serialize(profiles, AppJsonContext.Default.DeviceWarningProfileArray);
        SettingsProfileStore.WriteAtomically(PathOnDisk, "{\"profiles\":" + json + "}");

        _profiles = profiles;
    }
}