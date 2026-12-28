using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using RTXLens.Contracts.Warnings;
using System.Text.Json.Serialization;
using RTXLens.Contracts.Configuration;

namespace RTXLens.Service.Configuration;

internal static class RuntimeJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    public static WarningOptions ReadWarningOptions(IConfigurationSection section)
    {
        var warnings = SectionNode(section)?.Deserialize<WarningOptions>(Options) ?? new WarningOptions();

        return warnings with
        {
            Defaults = warnings.Defaults ?? new WarningPolicy(),
            Overrides = warnings.Overrides ?? new Dictionary<string, WarningPolicy>(StringComparer.Ordinal)
        };
    }

    private static JsonNode? SectionNode(IConfigurationSection section)
    {
        var children = section.GetChildren().ToArray();
        if (children.Length > 0)
        {
            return new JsonObject(children.Select(child => new KeyValuePair<string, JsonNode?>(child.Key, SectionNode(child))));
        }

        if (section.Value is not { } value)
        {
            return null;
        }

        if (bool.TryParse(value, out var boolean))
        {
            return JsonValue.Create(boolean);
        }

        try
        {
            return JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value);
        }
    }

    public static string Serialize(ServiceConfiguration configuration)
    {
        if (configuration.InstalledPolicy is not { } installed)
        {
            return JsonSerializer.Serialize(configuration, Options);
        }

        var document = JsonSerializer.SerializeToNode(configuration, Options)!.AsObject();
        document["installedPolicy"] = JsonSerializer.SerializeToNode(installed, Options);

        return document.ToJsonString(Options);
    }

    public static ServiceConfiguration Deserialize(string contents)
    {
        using var document = JsonDocument.Parse(contents);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a service configuration object.");
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var version)
                || version is < 0 or > ServiceConfiguration.CurrentSchemaVersion)
            {
                throw new NotSupportedException("Unsupported service configuration schema version.");
            }
        }

        var settings = document.Deserialize<ServiceConfiguration>(Options)!;
        return document.RootElement.TryGetProperty("installedPolicy", out var state)
            ? settings with { InstalledPolicy = state.Deserialize<RTXLens.Contracts.Fleet.AgentPolicy>(Options) } : settings;
    }

    public static ServiceConfiguration Upgrade(ServiceConfiguration configuration)
    {
        if (configuration.SchemaVersion is < 0 or > ServiceConfiguration.CurrentSchemaVersion)
        {
            throw new ArgumentException("Unsupported service configuration schema version.");
        }

        if (configuration.FleetManagement is null or { Port: < 1 or > 65535 } || configuration.Monitoring?.ConnectorProfiles is null
            || configuration.Monitoring.Selections is null || configuration.Warnings is null || configuration.Widget is null
            || configuration.Plugins is null)
        {
            throw new ArgumentException("Invalid service configuration.");
        }

        configuration.FleetManagement.ValidateNetwork();
        return configuration with { SchemaVersion = ServiceConfiguration.CurrentSchemaVersion };
    }

    public static ServiceConfiguration Clone(ServiceConfiguration configuration) =>
        JsonSerializer.Deserialize<ServiceConfiguration>(JsonSerializer.Serialize(configuration, Options), Options)! with { InstalledPolicy = configuration.InstalledPolicy };
}
