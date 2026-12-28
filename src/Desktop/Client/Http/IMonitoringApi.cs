using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Plugins.Asus.Contracts.Common;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.WireView.Contracts.Common;
using RTXLens.Plugins.WireView.Contracts.Input;

namespace RTXLens.Client.Http;

public interface IMonitoringApi
{
    Uri Address { get; }

    Task<FleetStatus> GetFleetStatusAsync(CancellationToken token) => throw new NotSupportedException();
    Task ClearFleetStorageAsync(CancellationToken token) => throw new NotSupportedException();
    Task ConfigureFleetRolesAsync(FleetManagementOptions options, CancellationToken token) => throw new NotSupportedException();
    Task<EnrollmentInvitation> CreateEnrollmentInvitationAsync(CancellationToken token) => throw new NotSupportedException();
    Task CancelEnrollmentInvitationAsync(CancellationToken token) => throw new NotSupportedException();
    Task<FleetEndpoint[]> DiscoverFleetManagersAsync(CancellationToken token) => throw new NotSupportedException();
    Task RequestFleetEnrollmentAsync(EnrollmentRequest enrollment, CancellationToken token) => throw new NotSupportedException();
    Task ConfirmManagerAsync(Guid linkId, CancellationToken token) => throw new NotSupportedException();
    Task ApproveWorkstationAsync(Guid linkId, CancellationToken token) => throw new NotSupportedException();
    Task RevokeWorkstationAsync(Guid linkId, CancellationToken token) => throw new NotSupportedException();
    Task EditLocalPolicyAsync(LocalPolicyEdit edit, CancellationToken token) => throw new NotSupportedException();
    Task LeaveFleetAsync(Guid linkId, CancellationToken token, bool restore = false) => throw new NotSupportedException();
    Task SetManagerPermissionsAsync(Guid linkId, FleetPermissions permissions, CancellationToken token, Guid[]? approvedBindings = null) => throw new NotSupportedException();

    Task<IdentificationFrame> IdentificationAsync(IdentificationRequest request, CancellationToken token) => throw new NotSupportedException();
    Task SetWidgetDevicesAsync(WidgetDevices devices, CancellationToken token) => Task.CompletedTask;
    Task<AssociationOverview> GetAssociationsAsync(CancellationToken token) => throw new NotSupportedException();
    Task<AssociationOverview> SaveAssociationsAsync(HardwareAssociations changes, CancellationToken token) => throw new NotSupportedException();
    Task<DisplayIdentification[]> IdentifyDisplayAsync(DisplayRequest request, bool restore, CancellationToken token) => throw new NotSupportedException();
    Task<RTXLens.Contracts.Updates.ServiceVersionResponse?> GetVersionAsync(CancellationToken token);
    Task<HealthResponse> GetHealthAsync(CancellationToken token);
    Task<PluginCatalog> GetPluginsAsync(CancellationToken token);

    Task<SettingsProfileCatalog> GetSettingsProfilesAsync(CancellationToken token) =>
        Task.FromException<SettingsProfileCatalog>(new NotSupportedException("GPU settings profiles require a running monitoring service."));

    Task<SettingsProfileCatalog> ApplySettingsProfileAsync(SettingsProfileRequest request, CancellationToken token) =>
        Task.FromException<SettingsProfileCatalog>(new NotSupportedException("GPU settings profiles require a running monitoring service."));

    Task<SettingsProfileCatalog> UpdateSettingsProfileAsync(SettingsProfile profile, CancellationToken token) =>
        Task.FromException<SettingsProfileCatalog>(new NotSupportedException("Editing saved GPU chart profiles requires the monitoring service."));

    Task<SettingsProfileCatalog> DeleteSettingsProfileAsync(string id, CancellationToken token) =>
        Task.FromException<SettingsProfileCatalog>(new NotSupportedException("Deleting GPU chart profiles requires the monitoring service."));

    Task<DeviceWarningProfileCatalog> GetDeviceWarningProfilesAsync(CancellationToken token) =>
        Task.FromException<DeviceWarningProfileCatalog>(new NotSupportedException("Warning profiles require a running monitoring service."));

    Task RestoreGpuPowerAsync(string gpuId, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Power reactions require the local monitoring service."));

    Task SaveDeviceWarningProfileAsync(DeviceWarningProfile profile, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Warning profiles require a running monitoring service."));

    Task DeleteDeviceWarningProfileAsync(string id, CancellationToken token) =>
        Task.FromException(new NotSupportedException("Warning profiles require a running monitoring service."));

    Task<WarningShutdownReason?> GetWarningShutdownAsync(CancellationToken token) => Task.FromResult<WarningShutdownReason?>(null);
    Task AcknowledgeWarningShutdownAsync(string id, CancellationToken token) => Task.CompletedTask;

    Task<ConfigurationSnapshot> GetConfigurationAsync(CancellationToken token);
    Task<ConfigurationSnapshot> SetConfigurationAsync(ServiceConfiguration configuration, string version, CancellationToken token);
    Task<DeviceConfig> GetWireViewConfigurationAsync(string deviceId, CancellationToken token);

    Task<DeviceConfig> ApplyWireViewConfigurationAsync(string deviceId, DeviceConfig changes, CancellationToken token) =>
        Task.FromException<DeviceConfig>(new NotSupportedException("Device settings can only be saved to a connected WireView."));

    Task<AsusDeviceInfo[]> GetAsusDevicesAsync(CancellationToken token);
    Task<NvidiaDeviceInfo[]> GetNvidiaDevicesAsync(CancellationToken token) => Task.FromResult(Array.Empty<NvidiaDeviceInfo>());
    Task<MsiDeviceInfo[]> GetMsiDevicesAsync(CancellationToken token);

    Task<RTXLens.Plugins.Msi.Contracts.Telemetry.MsiSnapshot> GetMsiSnapshotAsync(CancellationToken token) =>
        Task.FromException<RTXLens.Plugins.Msi.Contracts.Telemetry.MsiSnapshot>(
            new NotSupportedException("MSI fan telemetry is unavailable from this connection."));

    Task ClearWireViewFaultsAsync(string deviceId, ClearFaultsRequest request, CancellationToken token);
    Task RestartPluginAsync(string pluginId, CancellationToken token);
    Task RestartServiceAsync(CancellationToken token);
    IAsyncEnumerable<SensorSnapshot> ReadSensorsAsync(CancellationToken token);
}
