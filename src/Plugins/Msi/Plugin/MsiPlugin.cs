using RTXLens.Plugins.Msi.Contracts;
using Microsoft.Extensions.Logging;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Configuration;
using RTXLens.Core.Diagnostics;
using RTXLens.Plugins.Msi.Control;
using RTXLens.Contracts.Enums;
using RTXLens.Core.Plugins;
using RTXLens.Plugins.Msi.Configuration;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Plugins.Msi.Contracts.Telemetry;
using RTXLens.Plugins.Msi.Device;
using RTXLens.Plugins.Msi.Mapping;

namespace RTXLens.Plugins.Msi;

public sealed class MsiPlugin(PluginSettings settings, TimeProvider clock, IMsiPsuReader reader, ILogger<MsiPlugin>? logger = null,
    Func<IMsiPsuReader>? createReader = null) : ISensorPlugin
{
    public const string PluginId = MsiIdentity.Id;

    private readonly Dictionary<string, IMsiPsuReader> _additional = new(StringComparer.OrdinalIgnoreCase);

    private MsiOptions _options = MsiSettings.GetOptions(settings);
    public PluginDescriptor Descriptor { get; private set; } = Describe(settings);
    public MsiSnapshot? Latest { get; private set; }
    public MsiDeviceInfo[] Devices => reader.Devices;

    public void ApplySettings(PluginSettings settings)
    {
        var options = MsiSettings.GetOptions(settings);

        if (_options.DevicePath != options.DevicePath || _options.FanControl != options.FanControl
                                                      || _options.FanDutyPercent != options.FanDutyPercent || !_options.FanCurve.Matches(options.FanCurve))
        {
            DisposeAdditional();
            reader.ReleaseFanControl();

            logger?.LogActivity(LogLevel.Information, "msi.fan-settings-changed", MsiFanControlSession.ActivitySource,
                "PSU fan settings applied.", $"Mode: {options.FanControl}.");
        }

        _options = options;
        Latest = null;

        Descriptor = Describe(settings);
    }

    public ValueTask<PluginSample> PollAsync(CancellationToken cancellationToken)
    {
        Latest = null;

        var devices = createReader is null ? [] : reader.Devices;

        var sample = devices.Length > 1 || (devices.Length == 1 && _options.DevicePath is { } selected && devices[0].DeviceId != selected)
            ? Read(reader, _options, cancellationToken)
            : reader.Read(_options, clock.GetUtcNow(), cancellationToken);

        var additional = new List<SensorReading>();
        if (createReader is not null)
        {
            var primary = sample?.DeviceId ?? _options.DevicePath;
            var paths = devices.Select(device => device.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (primary is not null)
            {
                paths.Remove(primary);
            }

            foreach (var removed in _additional.Keys.Where(id => !paths.Contains(id)).ToArray())
            {
                _additional[removed].Dispose();
                _additional.Remove(removed);
            }

            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!_additional.TryGetValue(path, out var secondary))
                {
                    _additional[path] = secondary = createReader();
                }

                if (Read(secondary, new MsiOptions(path), cancellationToken) is { } other)
                {
                    additional.AddRange(MsiSnapshotMapper.Create(other));
                }
            }
        }

        if (sample is null && additional.Count == 0)
        {
            return ValueTask.FromResult(new PluginSample(PluginState.NoDevice, [], "No supported MSI PSU is reporting."));
        }

        Latest = sample;
        var message = sample?.FanControllerMessage is { } failure ? "Automatic fan fallback - " + failure
            : sample is null ? "Monitoring additional PSUs" : sample.Model + " · revision " + sample.Revision;

        return ValueTask.FromResult(new PluginSample(PluginState.Ready, sample is null ? [] : MsiSnapshotMapper.Create(sample), message)
            { AdditionalSensors = [.. additional] });
    }

    private MsiSnapshot? Read(IMsiPsuReader source, MsiOptions options, CancellationToken token)
    {
        try
        {
            return source.Read(options, clock.GetUtcNow(), token);
        }
        catch (Exception error) when (error is IOException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            logger?.LogWarning(error, "Could not read MSI PSU {Device}", options.DevicePath);
            return null;
        }
    }

    private void DisposeAdditional()
    {
        foreach (var secondary in _additional.Values)
        {
            secondary.Dispose();
        }

        _additional.Clear();
    }

    public void Dispose()
    {
        Latest = null;

        DisposeAdditional();
        reader.Dispose();
    }

    private static PluginDescriptor Describe(PluginSettings settings) => new(PluginId, MsiIdentity.PluginName,
        TimeSpan.FromMilliseconds(settings.PollIntervalMs), TimeSpan.FromMilliseconds(settings.StaleAfterMs));
}