using System.Text.Json.Serialization;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Diagnostics;
using RTXLens.Contracts.Sensors;
using RTXLens.Contracts.Discovery;

namespace RTXLens.Service;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.DebugPowerFrame))]
[JsonSerializable(typeof(Contracts.Fleet.EnrollmentRequest))]
[JsonSerializable(typeof(Contracts.Fleet.EnrollmentInvitation))]
[JsonSerializable(typeof(Contracts.Fleet.ManagerAccess))]
[JsonSerializable(typeof(Contracts.Fleet.FleetEndpoint[]))]
[JsonSerializable(typeof(Contracts.Configuration.FleetManagementOptions))]
[JsonSerializable(typeof(Contracts.Fleet.FleetDashboard))]
[JsonSerializable(typeof(Contracts.Fleet.FleetStatus))]
[JsonSerializable(typeof(Fleet.FleetState))]
[JsonSerializable(typeof(Fleet.FleetSessionMessage))]
[JsonSerializable(typeof(Services.PowerJournal))]
[JsonSerializable(typeof(Services.ForegroundFrameRate.Reading))]
[JsonSerializable(typeof(Contracts.Monitoring.FramePacingPage))]
[JsonSerializable(typeof(SensorSnapshot))]
[JsonSerializable(typeof(ServiceLogEntry))]
[JsonSerializable(typeof(ServiceLogPage))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(Contracts.Updates.ServiceVersionResponse))]
[JsonSerializable(typeof(IdentificationRequest))]
[JsonSerializable(typeof(IdentificationFrame))]
[JsonSerializable(typeof(AssociationOverview))]
[JsonSerializable(typeof(WidgetDevices))]
[JsonSerializable(typeof(HardwareAssociations))]
[JsonSerializable(typeof(DisplayRequest))]
[JsonSerializable(typeof(DisplayIdentification[]))]
[JsonSerializable(typeof(PluginCatalog))]
[JsonSerializable(typeof(HardwareInventory))]
[JsonSerializable(typeof(Hardware.Nvidia.GpuTelemetry[]))]
[JsonSerializable(typeof(Services.MachineIdentity))]
[JsonSerializable(typeof(Services.DisplayRestore[]))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.ConfigurationSnapshot))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.ServiceConfiguration))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.PluginSettings))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.SettingsProfile))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.SettingsProfileCatalog))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.SettingsProfileRequest))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.DeviceWarningProfile[]))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.DeviceWarningProfileCatalog))]
[JsonSerializable(typeof(RTXLens.Contracts.Configuration.WarningShutdownReason))]
internal partial class AppJsonContext : JsonSerializerContext;
