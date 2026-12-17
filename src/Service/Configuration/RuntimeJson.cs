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
        Converters = { new JsonStringEnumConverter() }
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

        try { return JsonNode.Parse(value); }
        catch (JsonException) { return JsonValue.Create(value); }
    }

    public static string Serialize(ServiceConfiguration configuration) => JsonSerializer.Serialize(configuration, Options);

    public static ServiceConfiguration Deserialize(string contents)
    {
        using var document = JsonDocument.Parse(contents);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Expected a service configuration object.");
        }

        // Check before binding any fields whose shape could change in a newer release.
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

        return document.Deserialize<ServiceConfiguration>(Options)!;
    }

    public static ServiceConfiguration Upgrade(ServiceConfiguration configuration)
    {
        if (configuration.SchemaVersion is < 0 or > ServiceConfiguration.CurrentSchemaVersion)
        {
            throw new ArgumentException("Unsupported service configuration schema version.");
        }

        if (configuration.FleetManagement is null || configuration.Monitoring?.ConnectorProfiles is null
            || configuration.Monitoring.Selections is null || configuration.Warnings is null || configuration.Widget is null
            || configuration.Plugins is null || configuration.Plugins.Values.Any(settings => settings is null))
        {
            throw new ArgumentException("Invalid service configuration.");
        }

        // Legacy files have no schema version. Keep their sensor and warning target IDs intact.
        return configuration with { SchemaVersion = ServiceConfiguration.CurrentSchemaVersion };
    }

    public static ServiceConfiguration Clone(ServiceConfiguration configuration) =>
        JsonSerializer.Deserialize<ServiceConfiguration>(Serialize(configuration), Options)!;
}
