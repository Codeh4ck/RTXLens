namespace RTXLens.Contracts.Monitoring;

public static class ServiceRoutes
{
    public const string FleetDeployments = "fleet/deployments";
    public const string FleetPolicies = "fleet/policies";
    public const string FleetGroups = "fleet/groups";
    public const string FleetArchive = "fleet/archive";
    public const string FleetDashboard = "fleet/dashboard";
    public const string FleetStatus = "fleet/status";
    public const string FleetStorage = "fleet/storage";
    public const string FleetRoles = "fleet/roles";
    public const string EnrollmentInvitation = "fleet/invitation";
    public const string ManagerDiscovery = "fleet/discovery";
    public const string FleetEnrollment = "fleet/enrollment";
    public const string FleetWorkstations = "fleet/workstations";
    public const string Version = "version";
    public const string Health = "health";
    public const string GpuTelemetry = "hardware/gpus";
    public const string WidgetDevices = "hardware/widget-devices";
    public const string Associations = "hardware/associations";
    public const string IdentificationSession = "hardware/identification/session";
    public const string IdentifyDisplay = "hardware/identification/display";
    public const string HardwareInventory = "hardware/inventory";
    public const string Plugins = "plugins";
    public const string Configuration = "configuration";
    public const string SettingsProfiles = "settings-profiles";
    public const string WarningProfiles = "warning-profiles";
    public const string WarningShutdown = "warning-shutdown";
    public const string WarningHistory = "warnings/history";
    public const string WarningStream = "warnings/stream";
    public const string ForegroundFrameRate = "foreground-fps";
    public const string FramePacing = "frame-pacing";
    public const string WidgetFrameRate = "foreground-fps/widget";
    public const string ForegroundFrameRateUnitHeader = "X-RTXLens-Frame-Rate-Unit";
    public const string Sensors = "sensors";
    public const string Logs = "logs";
    public const string Restart = "restart";
}
