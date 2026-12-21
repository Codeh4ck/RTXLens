using RTXLens.Plugins.GenericNvidia.Contracts;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using System.Runtime.CompilerServices;
using RTXLens.Client.Http;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Enums;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Sensors;
using RTXLens.Debugging.Models;
using RTXLens.Plugins.Asus.Contracts.Common;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Plugins.WireView.Contracts.Common;
using RTXLens.Plugins.WireView.Contracts.Input;

namespace RTXLens.Debugging.Api;

public sealed partial class DebugMonitoringApi(DebugSession session, TimeProvider clock) : IMonitoringApi
{
    public Task<Contracts.Updates.ServiceVersionResponse?> GetVersionAsync(CancellationToken token) =>
        Task.FromResult<Contracts.Updates.ServiceVersionResponse?>(new(1, "1.0.0"));

    public Uri Address { get; } = new("http://debug.invalid/");
    private DebugFrame Current => session.Compose(clock.GetUtcNow());

    public Task<PluginCatalog> GetPluginsAsync(CancellationToken token) => Task.FromResult(Current.Catalog);

    public Task<ConfigurationSnapshot> GetConfigurationAsync(CancellationToken token) => Task.FromResult(Current.Configuration);

    public Task<HealthResponse> GetHealthAsync(CancellationToken token) =>
        Task.FromResult(new HealthResponse("DEBUG", clock.GetUtcNow(), 0, Current.Snapshot.Plugins, 0));

    public Task<ConfigurationSnapshot> SetConfigurationAsync(ServiceConfiguration configuration, string version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        session.SetConfiguration(configuration, version);
        return Task.FromResult(Current.Configuration);
    }

    private DeviceWarningProfileCatalog Profiles => session.WorkstationCatalog ?? throw new ArgumentException("Multi-GPU simulation has ended.");

    public Task<DeviceWarningProfileCatalog> GetDeviceWarningProfilesAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Profiles);
    }

    public Task SaveDeviceWarningProfileAsync(DeviceWarningProfile profile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!profile.IsValid())
        {
            throw new ArgumentException("Invalid debug warning profile.");
        }

        var profiles = Profiles.Profiles.ToList();
        var index = profiles.FindIndex(item => item.Id == profile.Id);

        if (index < 0)
        {
            profiles.Add(profile);
        }
        else
        {
            profiles[index] = profile;
        }

        session.UpdateWorkstationProfiles([.. profiles]);
        return Task.CompletedTask;
    }

    public Task DeleteDeviceWarningProfileAsync(string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        session.UpdateWorkstationProfiles([.. Profiles.Profiles.Where(item => item.Id != id)]);

        return Task.CompletedTask;
    }

    public Task<DeviceConfig> GetWireViewConfigurationAsync(string deviceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        RestoreExpiredDisplays();
        var configuration = session.GetSimulatedWireViewConfiguration(deviceId) ?? throw new IOException("The simulated WireView Pro II is not available.");

        return Task.FromResult(configuration with { });
    }

    public Task<DeviceConfig> ApplyWireViewConfigurationAsync(string deviceId, DeviceConfig changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RestoreExpiredDisplays();

        return _displays.ContainsKey(deviceId)
            ? throw new ArgumentException("Restore the display before editing settings.")
            : Task.FromResult(session.ApplySimulatedWireViewConfiguration(deviceId, changes));
    }

    public Task<NvidiaDeviceInfo[]> GetNvidiaDevicesAsync(CancellationToken token) =>
        Task.FromResult<NvidiaDeviceInfo[]>(session.Workstation.Enabled
            ? [.. session.Workstation.Devices().Select(item => new NvidiaDeviceInfo(item.Id, item.Name, item.LegacyId))]
            : [new(session.Plugins.Single(plugin => plugin.Id == NvidiaIdentity.Id).DeviceId, "DEBUG GeForce RTX GPU", "debug-nvidia")]);

    public Task<AsusDeviceInfo[]> GetAsusDevicesAsync(CancellationToken token) =>
        Task.FromResult<AsusDeviceInfo[]>(session.Workstation.Enabled
            ? [.. session.Workstation.Devices().Where(item => item.Astral).Select(item => new AsusDeviceInfo(item.Id, item.Name))]
            : [new AsusDeviceInfo(session.Plugins[1].DeviceId, "DEBUG ROG Astral")]);

    public Task<MsiDeviceInfo[]> GetMsiDevicesAsync(CancellationToken token) =>
        Task.FromResult<MsiDeviceInfo[]>([new MsiDeviceInfo(session.Plugins[2].DeviceId, "DEBUG MPG TS PSU")]);

    public Task ClearWireViewFaultsAsync(string deviceId, ClearFaultsRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var plugin = session.FindWireView(deviceId) ?? throw new IOException("The simulated WireView is not available.");

        foreach (var metric in plugin.Metrics.Where(metric => metric.Definition.Metric is SensorMetric.FaultStatus or SensorMetric.FaultLog))
        {
            var mask = metric.Definition.Metric == SensorMetric.FaultStatus ? request.FaultStatusMask : request.FaultLogMask;
            if (mask == 0)
            {
                continue;
            }

            metric.Value = (ushort)metric.Value & ~mask;
            metric.ModeIndex = (int)DebugMetricMode.Fixed;
        }

        return Task.CompletedTask;
    }

    public Task RestartPluginAsync(string pluginId, CancellationToken token)
    {
        session.RestartAlerts();
        return Task.CompletedTask;
    }

    public Task RestartServiceAsync(CancellationToken token)
    {
        session.RestartAlerts();
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<SensorSnapshot> ReadSensorsAsync([EnumeratorCancellation] CancellationToken token)
    {
        while (session.Enabled && !token.IsCancellationRequested)
        {
            yield return Current.Snapshot;
            await Task.Delay(TimeSpan.FromSeconds(1), clock, token);
        }
    }
}
