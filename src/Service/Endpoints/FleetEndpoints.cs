using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Monitoring;
using RTXLens.Service.Fleet;

namespace RTXLens.Service.Endpoints;

internal static class FleetEndpoints
{
    public static void MapFleetEndpoints(this RouteGroupBuilder desktop)
    {
        desktop.MapPost("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}/actions",
            async (Guid linkId, WorkstationCommand command, FleetService service, CancellationToken token) =>
                Results.Json(await service.SendWorkstationCommandAsync(linkId, command, token), AppJsonContext.Default.WorkstationResult));

        desktop.MapPost("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}/acknowledge",
            (Guid linkId, string episode, FleetService service, CancellationToken token) =>
                service.AcknowledgeWarningAsync(linkId, episode, token));

        desktop.MapGet("/" + ServiceRoutes.FleetDeployments + "/{id:guid}",
            async (Guid id, FleetService service, CancellationToken token) =>
                Results.Json(await service.ReadDeploymentAsync(id, token), AppJsonContext.Default.WorkstationDeploymentArray));

        desktop.MapPost("/" + ServiceRoutes.FleetDeployments,
            (DeploymentRequest request, FleetService service, CancellationToken token) => service.DeployAsync(request, token));

        desktop.MapPut("/" + ServiceRoutes.FleetDeployments + "/local",
            (LocalPolicyEdit edit, FleetService service, CancellationToken token) => service.EditLocalSettingAsync(edit, token));

        desktop.MapPut("/" + ServiceRoutes.FleetPolicies,
            async (FleetPolicy policy, FleetService service, CancellationToken token) =>
                Results.Json(await service.SavePolicyAsync(policy, token), AppJsonContext.Default.FleetPolicy));

        desktop.MapDelete("/" + ServiceRoutes.FleetPolicies + "/{id:guid}",
            (Guid id, FleetService service, CancellationToken token) => service.DeletePolicyAsync(id, token));

        desktop.MapPut("/" + ServiceRoutes.FleetGroups,
            async (FleetGroup group, FleetService service, CancellationToken token) =>
                Results.Json(await service.SaveGroupAsync(group, token), AppJsonContext.Default.FleetGroup));

        desktop.MapDelete("/" + ServiceRoutes.FleetGroups + "/{id:guid}",
            (Guid id, FleetService service, CancellationToken token) => service.DeleteGroupAsync(id, token));

        desktop.MapPost("/" + ServiceRoutes.FleetArchive,
            async (FleetArchiveQuery query, FleetService service, CancellationToken token) =>
                Results.Json(await service.BrowseArchiveAsync(query, token), AppJsonContext.Default.FleetArchivePage));

        desktop.MapDelete("/" + ServiceRoutes.FleetStorage,
            (FleetService service, CancellationToken token) => service.ClearStorageAsync(token));

        desktop.MapGet("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}/activity",
            async (Guid linkId, long? before, FleetService service, CancellationToken token) =>
                Results.Json(await service.GetActivityAsync(linkId, before, token), AppJsonContext.Default.FleetActivityPage));

        desktop.MapGet("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}/history",
            async (Guid linkId, long? before, FleetService service, CancellationToken token) =>
                Results.Json(await service.GetHistoryAsync(linkId, before, token), AppJsonContext.Default.FleetHistoryPage));

        desktop.MapGet("/" + ServiceRoutes.FleetDashboard,
            async (Guid? details, string? gpuId, bool? liveOnly, FleetService service, CancellationToken token) =>
                Results.Json(await service.GetFleetDashboardAsync(details, token, gpuId, liveOnly == true), AppJsonContext.Default.FleetDashboard));

        desktop.MapGet("/" + ServiceRoutes.FleetStatus,
            async (FleetService service, CancellationToken token) => Results.Json(await service.GetFleetStatusAsync(token), AppJsonContext.Default.FleetStatus));

        desktop.MapPut("/" + ServiceRoutes.FleetRoles,
            (FleetManagementOptions options, FleetService service, CancellationToken token) => service.ConfigureFleetRolesAsync(options, token));

        desktop.MapPost("/" + ServiceRoutes.EnrollmentInvitation,
            async (FleetService service, CancellationToken token) => Results.Json(await service.CreateEnrollmentInvitationAsync(token), AppJsonContext.Default.EnrollmentInvitation));

        desktop.MapDelete("/" + ServiceRoutes.EnrollmentInvitation, (FleetService service, CancellationToken token) => service.CancelEnrollmentInvitationAsync(token));

        desktop.MapPost("/" + ServiceRoutes.ManagerDiscovery,
            async (FleetService service, CancellationToken token) => Results.Json(await service.DiscoverFleetManagersAsync(token), AppJsonContext.Default.FleetEndpointArray));

        desktop.MapPost("/" + ServiceRoutes.FleetEnrollment,
            (EnrollmentRequest enrollment, FleetService service, CancellationToken token) => service.RequestEnrollmentAsync(enrollment, token));

        desktop.MapPost("/" + ServiceRoutes.FleetEnrollment + "/{linkId:guid}/confirm",
            (Guid linkId, FleetService service, CancellationToken token) => service.ConfirmManagerAsync(linkId, token));

        desktop.MapDelete("/" + ServiceRoutes.FleetEnrollment + "/{linkId:guid}",
            (Guid linkId, bool? restore, FleetService service, CancellationToken token) => service.LeaveFleetAsync(linkId, token, restore == true));

        desktop.MapPut("/" + ServiceRoutes.FleetEnrollment + "/{linkId:guid}/permissions",
            (Guid linkId, ManagerAccess access, FleetService service, CancellationToken token) => service.SetManagerPermissionsAsync(linkId, access.Permissions, token, access.ApprovedBindings));

        desktop.MapPost("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}/approve",
            (Guid linkId, FleetService service, CancellationToken token) => service.ApproveWorkstationAsync(linkId, token));

        desktop.MapDelete("/" + ServiceRoutes.FleetWorkstations + "/{linkId:guid}",
            (Guid linkId, FleetService service, CancellationToken token) => service.RevokeWorkstationAsync(linkId, token));
    }
}
