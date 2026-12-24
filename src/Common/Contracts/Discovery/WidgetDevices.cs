namespace RTXLens.Contracts.Discovery;

public sealed record WidgetDevices(string? Nvidia, string? Astral, string? WireView, string? Msi, string? Connector)
{
    public string? AstralPsu { get; init; }
    public string? AstralConnector { get; init; }
    public string? WireViewPsu { get; init; }
    public string? WireViewConnector { get; init; }

    public bool IsValid() => new[] { Connector, AstralConnector, WireViewConnector }.All(port => port is null or "1" or "2") &&
        new[] { Nvidia, Astral, WireView, Msi, AstralPsu, WireViewPsu }.All(id => id is null || (id.Length <= 512 && !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl)));
}
