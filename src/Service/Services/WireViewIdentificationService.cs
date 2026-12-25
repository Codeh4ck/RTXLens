using System.Text.Json;
using RTXLens.Contracts.Discovery;
using RTXLens.Core.Plugins;
using RTXLens.Plugins.WireView;
using RTXLens.Plugins.WireView.Contracts.Common;
using RTXLens.Plugins.WireView.Device;
using RTXLens.Service.Configuration;

namespace RTXLens.Service.Services;

internal sealed record DisplayRestore(DisplayIdentification Status, int Layout, byte? Firmware,
    DeviceDisplayConfig Original, DeviceDisplayConfig Temporary);

internal sealed class WireViewIdentificationService : BackgroundService, IWireViewDisplayGuard
{
    private readonly PluginRuntimeManager _runtime;
    private readonly HardwareInventoryService _inventory;

    private readonly ILogger<WireViewIdentificationService> _logger;

    private readonly TimeProvider _clock;
    private readonly string _path;
    private readonly Lock _identificationLock = new();
    private readonly bool _unreadable;

    private readonly Dictionary<string, DisplayRestore> _pending = [];

    private readonly Dictionary<string, DateTimeOffset> _retry = [];

    public WireViewIdentificationService(ILogger<WireViewIdentificationService> logger, TimeProvider clock, PluginRuntimeManager runtime,
        HardwareInventoryService inventory, RuntimeConfigurationFile file)
    {
        _runtime = runtime;
        _inventory = inventory;
        _clock = clock;
        _logger = logger;

        _path = Path.Combine(Path.GetDirectoryName(file.Path)!, "wireview-restoration.json");

        if (File.Exists(_path))
        {
            try
            {
                var entries = JsonSerializer.Deserialize(File.ReadAllText(_path), AppJsonContext.Default.DisplayRestoreArray)
                              ?? throw new InvalidDataException("Empty display recovery data.");

                foreach (var item in entries)
                {
                    if (item?.Status is null || string.IsNullOrWhiteSpace(item.Status.HardwareId) || item.Original is null || item.Temporary is null)
                    {
                        throw new InvalidDataException("Invalid display recovery data.");
                    }

                    _pending.Add(item.Status.HardwareId, item with { Status = item.Status with { ExpiresAt = clock.GetUtcNow() } });
                }
            }
            catch (Exception error) when (error is JsonException or IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                _pending.Clear();
                _unreadable = true;

                logger.LogError(error, "Unable to load WireView display recovery information");
            }
        }
    }

    public DisplayIdentification[] Status
    {
        get
        {
            using (_identificationLock.EnterScope())
            {
                return [.. _pending.Values.Select(item => item.Status)];
            }
        }
    }

    public void CheckSettingsAccess(IWireViewDeviceReader reader)
    {
        using (_identificationLock.EnterScope())
        {
            if (_pending.Count > 0 && (reader.ReadIdentifiedConfig() is not { } identity || _pending.ContainsKey(identity.HardwareId)))
            {
                throw new ArgumentException("Restore the WireView display before editing device settings.");
            }
        }
    }

    public async Task<DisplayIdentification[]> ChangeAsync(DisplayRequest request, bool restore, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.HardwareId);
        if (_unreadable)
        {
            throw new ArgumentException("Check the WireView display recovery file and restart the service before identification.");
        }
        if (restore && Status.All(item => item.HardwareId != request.HardwareId))
        {
            return Status;
        }

        var device = _inventory.Discover(token).Devices.SingleOrDefault(item =>
            item.PluginId == WireViewPlugin.PluginId && item.HardwareId == request.HardwareId
            && item.Capabilities.Contains(PluginCapability.DeviceConfigurationRead))
            ?? throw new ArgumentException("Reconnect the same supported WireView and refresh its identity.");

        return await _runtime.ExecuteAsync(WireViewPlugin.PluginId, plugin =>
        {
            var reader = ((WireViewPlugin)plugin).Reader.FindDevice(device.DeviceId) ?? throw new PluginUnavailableException("The selected WireView is not reporting.");
            return Change(reader, request, restore);
        }, token);
    }

    internal DisplayIdentification[] Change(IWireViewDeviceReader reader, DisplayRequest request, bool restore)
    {
        using (_identificationLock.EnterScope())
        {
            var id = request.HardwareId;
            var identity = reader.ReadIdentifiedConfig();

            if (identity is null || identity.HardwareId != id || identity.Config is not { EditToken: not null, Display: { } display } config)
            {
                throw new ArgumentException("The WireView changed or its display settings cannot be edited.");
            }

            if (restore)
            {
                if (!_pending.TryGetValue(id, out var saved))
                {
                    return Status;
                }

                if (config.Version != saved.Layout || config.FirmwareVersion != saved.Firmware)
                {
                    throw new ArgumentException("WireView firmware changed. Review the saved display settings.");
                }

                var desired = RestoreDisplay(display, saved);
                if (desired != display)
                {
                    Verify(reader, config, desired);
                }

                _pending.Remove(id);
                _retry.Remove(id);

                try
                {
                    Persist();
                }
                catch
                {
                    _pending[id] = saved;
                    throw;
                }
            }
            else
            {
                if (_pending.ContainsKey(id))
                {
                    throw new ArgumentException("This display already has a pending restoration.");
                }

                if (reader.TryReadSensors(CancellationToken.None) is not { FaultStatus: 0 })
                {
                    throw new ArgumentException("A fresh, fault-free WireView reading is required.");
                }

                var (temporary, cue) = DisplayCue.Create(display, request);
                var status = new DisplayIdentification(id, cue, _clock.GetUtcNow().AddSeconds(15));

                _pending.Add(id, new(status, config.Version, config.FirmwareVersion, display, temporary));
                try
                {
                    Persist();
                }
                catch
                {
                    _pending.Remove(id);
                    throw;
                }

                Verify(reader, config, temporary);
            }

            return Status;
        }
    }

    private static void Verify(IWireViewDeviceReader reader, DeviceConfig current, DeviceDisplayConfig desired)
    {
        if (reader.PreviewDisplay(current with { Display = desired }).Display != desired)
        {
            throw new IOException("Unable to verify the WireView display.");
        }
    }

    internal static DeviceDisplayConfig RestoreDisplay(DeviceDisplayConfig current, DisplayRestore saved)
    {
        var original = saved.Original;
        var temporary = saved.Temporary;

        return current with
        {
            Rotation = Restore(current.Rotation, original.Rotation, temporary.Rotation),
            BackgroundColor = Restore(current.BackgroundColor, original.BackgroundColor, temporary.BackgroundColor),
            PrimaryColor = Restore(current.PrimaryColor, original.PrimaryColor, temporary.PrimaryColor),
            SecondaryColor = Restore(current.SecondaryColor, original.SecondaryColor, temporary.SecondaryColor),
            HighlightColor = Restore(current.HighlightColor, original.HighlightColor, temporary.HighlightColor),
            BackgroundBitmapId = Restore(current.BackgroundBitmapId, original.BackgroundBitmapId, temporary.BackgroundBitmapId),
            Inversion = Restore(current.Inversion, original.Inversion, temporary.Inversion)
        };

        static T Restore<T>(T value, T before, T after)
        {
            if (Equals(before, after) || Equals(value, before))
            {
                return value;
            }

            return Equals(value, after) ? before : throw new ArgumentException("Display edited elsewhere. Review before retrying restoration.");
        }
    }

    private void Persist() => SettingsProfileStore.WriteAtomically(_path,
        JsonSerializer.Serialize([.. _pending.Values], AppJsonContext.Default.DisplayRestoreArray));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _clock);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var status in Status)
            {
                var now = _clock.GetUtcNow();
                using (_identificationLock.EnterScope())
                {
                    if (status.ExpiresAt > now || _retry.GetValueOrDefault(status.HardwareId) > now)
                    {
                        continue;
                    }
                }

                try
                {
                    await ChangeAsync(new(status.HardwareId, 0), true, stoppingToken);
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    using (_identificationLock.EnterScope())
                    {
                        if (_pending.TryGetValue(status.HardwareId, out var pending) && pending.Status == status)
                        {
                            if (status.Error is null)
                            {
                                _logger.LogWarning(error, "WireView display restoration pending");
                            }

                            _pending[status.HardwareId] = pending with { Status = status with { Error = error.Message } };
                            _retry[status.HardwareId] = now.AddSeconds(15);
                        }
                    }
                }
            }
        }
    }
}
