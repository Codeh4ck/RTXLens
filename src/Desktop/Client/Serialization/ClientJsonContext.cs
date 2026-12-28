using System.Text.Json.Serialization;
using RTXLens.Plugins.GenericNvidia.Contracts.Configuration;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using RTXLens.Plugins.Msi.Contracts.Configuration;
using RTXLens.Plugins.Msi.Contracts.Devices;
using RTXLens.Plugins.Asus.Contracts.Configuration;
using RTXLens.Plugins.Asus.Contracts.Common;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Discovery;
using RTXLens.Contracts.Diagnostics;
using RTXLens.Contracts.Errors;
using RTXLens.Contracts.Health;
using RTXLens.Contracts.Sensors;
using RTXLens.Plugins.WireView.Contracts.Common;
using RTXLens.Plugins.WireView.Contracts.Input;

namespace RTXLens.Client.Serialization;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(Contracts.Fleet.WorkstationCommand))]
[JsonSerializable(typeof(Contracts.Fleet.WorkstationResult))]
[JsonSerializable(typeof(Contracts.Fleet.FleetDashboard))]
[JsonSerializable(typeof(Contracts.Fleet.FleetGroup))]
[JsonSerializable(typeof(Contracts.Fleet.DeploymentRequest))]
[JsonSerializable(typeof(Contracts.Fleet.LocalPolicyEdit))]
[JsonSerializable(typeof(Contracts.Fleet.WorkstationDeployment))]
[JsonSerializable(typeof(Contracts.Fleet.WorkstationDeployment[]))]
[JsonSerializable(typeof(Contracts.Fleet.DeploymentField[]))]
[JsonSerializable(typeof(Contracts.Fleet.FleetPolicy))]
[JsonSerializable(typeof(Contracts.Fleet.FleetArchiveQuery))]
[JsonSerializable(typeof(Contracts.Fleet.FleetArchivePage))]
[JsonSerializable(typeof(Contracts.Fleet.FleetStatus))]
[JsonSerializable(typeof(Contracts.Fleet.EnrollmentRequest))]
[JsonSerializable(typeof(Contracts.Fleet.EnrollmentInvitation))]
[JsonSerializable(typeof(Contracts.Fleet.ManagerAccess))]
[JsonSerializable(typeof(Contracts.Fleet.FleetEndpoint[]))]
[JsonSerializable(typeof(FleetManagementOptions))]
[JsonSerializable(typeof(SensorSnapshot))]
[JsonSerializable(typeof(Contracts.Warnings.WarningIncident[]))]
[JsonSerializable(typeof(ServiceLogPage))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(RTXLens.Contracts.Updates.ServiceVersionResponse))]
[JsonSerializable(typeof(RTXLens.Contracts.Updates.ReleaseManifest))]
[JsonSerializable(typeof(RTXLens.Contracts.Updates.ReleaseNotes))]
[JsonSerializable(typeof(IdentificationRequest))]
[JsonSerializable(typeof(IdentificationFrame))]
[JsonSerializable(typeof(AssociationOverview))]
[JsonSerializable(typeof(WidgetDevices))]
[JsonSerializable(typeof(HardwareAssociations))]
[JsonSerializable(typeof(DisplayRequest))]
[JsonSerializable(typeof(DisplayIdentification[]))]
[JsonSerializable(typeof(PluginCatalog))]
[JsonSerializable(typeof(ConfigurationSnapshot))]
[JsonSerializable(typeof(ServiceConfiguration))]
[JsonSerializable(typeof(PluginSettings))]
[JsonSerializable(typeof(AsusOptions))]
[JsonSerializable(typeof(GenericNvidiaOptions))]
[JsonSerializable(typeof(NvidiaDeviceInfo[]))]
[JsonSerializable(typeof(MsiOptions))]
[JsonSerializable(typeof(RTXLens.Plugins.Msi.Contracts.Telemetry.MsiSnapshot))]
[JsonSerializable(typeof(MsiDeviceInfo[]))]
[JsonSerializable(typeof(AsusDeviceInfo[]))]
[JsonSerializable(typeof(DeviceConfig))]
[JsonSerializable(typeof(ClearFaultsRequest))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(SettingsProfileCatalog))]
[JsonSerializable(typeof(SettingsProfileRequest))]
[JsonSerializable(typeof(SettingsProfile))]
[JsonSerializable(typeof(DebugPowerFrame))]
[JsonSerializable(typeof(DeviceWarningProfile))]
[JsonSerializable(typeof(DeviceWarningProfileCatalog))]
[JsonSerializable(typeof(WarningShutdownReason))]
public partial class ClientJsonContext : JsonSerializerContext;
