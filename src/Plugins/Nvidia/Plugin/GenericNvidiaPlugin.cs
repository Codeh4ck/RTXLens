using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Sensors;
using RTXLens.Core.Plugins;
using RTXLens.Contracts.Enums;
using RTXLens.Hardware.Nvidia;
using RTXLens.Plugins.GenericNvidia.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Hardware.Nvidia.Diagnostics;

namespace RTXLens.Plugins.GenericNvidia;

public sealed class GenericNvidiaPlugin(PluginSettings settings, NvidiaTelemetryReader reader, INvidiaDiagnosticsReader? diagnostics = null) : ISensorPlugin, IPollTimingSource
{
    public const string PluginId = NvidiaIdentity.Id;

    private readonly NvidiaPollTimings _timings = new();
    public string DescribeLastPoll() => _timings.ToString();

    private GenericNvidiaOptions _options = GenericNvidiaSettings.GetOptions(settings);

    public PluginDescriptor Descriptor { get; private set; } = Describe(settings);

    public void ApplySettings(PluginSettings settings)
    {
        reader.ClearGpu();

        _options = GenericNvidiaSettings.GetOptions(settings);
        Descriptor = Describe(settings);
    }

    public ValueTask<PluginSample> PollAsync(CancellationToken cancellationToken)
    {
        _timings.Clear();
        var additional = new List<SensorReading>();
        var sample = reader.ReadGpus(_options, Descriptor.StaleAfter, diagnostics, cancellationToken, out var readings, _timings, additional);

        cancellationToken.ThrowIfCancellationRequested();

        return ValueTask.FromResult(additional.Count == 0 && readings.All(reading => reading.Quality != ReadingQuality.Valid)
            ? new PluginSample(PluginState.NoDevice, [], "Selected desktop GeForce RTX GPU or supported telemetry is unavailable.")
            : new PluginSample(PluginState.Ready, readings, sample?.Device.Name) { AdditionalSensors = [.. additional] });
    }

    public void Dispose() => reader.ClearGpu(forgetSelection: true);

    private static PluginDescriptor Describe(PluginSettings settings) => new(PluginId, "Generic NVIDIA GPU",
        TimeSpan.FromMilliseconds(settings.PollIntervalMs), TimeSpan.FromMilliseconds(settings.StaleAfterMs));
}
