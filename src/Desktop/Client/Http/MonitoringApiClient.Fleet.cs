using System.Net.Http.Json;
using RTXLens.Client.Serialization;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Contracts.Monitoring;

namespace RTXLens.Client.Http;

public sealed partial class MonitoringApiClient
{
    public async Task<WorkstationResult> SendWorkstationCommandAsync(Guid linkId, WorkstationCommand command, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync($"{ServiceRoutes.FleetWorkstations}/{linkId}/actions", command, ClientJsonContext.Default.WorkstationCommand, token);
        await EnsureSuccessAsync(response, token);

        var result = await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.WorkstationResult, token);
        return result?.Id == command.Id ? result : throw new InvalidDataException("Missing workstation response.");
    }

    public async Task AcknowledgeFleetWarningAsync(Guid linkId, string episode, CancellationToken token)
    {
        var route = $"{ServiceRoutes.FleetWorkstations}/{linkId}/acknowledge?episode={Uri.EscapeDataString(episode)}";

        using var response = await http.PostAsync(route, null, token);
        await EnsureSuccessAsync(response, token);
    }

    public Task<FleetDashboard> GetFleetDashboardAsync(Guid? details, CancellationToken token, string? gpuId = null, bool liveOnly = false)
    {
        var route = ServiceRoutes.FleetDashboard + $"?liveOnly={liveOnly}";

        if (details is { } id)
        {
            route += $"&details={id}" + (gpuId is null ? "" : $"&gpuId={Uri.EscapeDataString(gpuId)}");
        }

        return GetAsync(route, ClientJsonContext.Default.FleetDashboard, token);
    }

    public Task<FleetStatus> GetFleetStatusAsync(CancellationToken token) =>
        GetAsync(ServiceRoutes.FleetStatus, ClientJsonContext.Default.FleetStatus, token);

    public Task<WorkstationDeployment[]> GetFleetDeploymentAsync(Guid id, CancellationToken token) =>
        GetAsync($"{ServiceRoutes.FleetDeployments}/{id}", ClientJsonContext.Default.WorkstationDeploymentArray, token);

    public async Task DeployFleetPoliciesAsync(DeploymentRequest request, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(ServiceRoutes.FleetDeployments, request, ClientJsonContext.Default.DeploymentRequest, token);
        await EnsureSuccessAsync(response, token);
    }

    public async Task EditLocalPolicyAsync(LocalPolicyEdit edit, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync(ServiceRoutes.FleetDeployments + "/local", edit, ClientJsonContext.Default.LocalPolicyEdit, token);
        await EnsureSuccessAsync(response, token);
    }

    public async Task<FleetPolicy> SaveFleetPolicyAsync(FleetPolicy policy, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync(ServiceRoutes.FleetPolicies, policy, ClientJsonContext.Default.FleetPolicy, token);
        await EnsureSuccessAsync(response, token);

        return await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.FleetPolicy, token) ?? throw new InvalidDataException("Missing fleet policy.");
    }

    public Task DeleteFleetPolicyAsync(Guid id, CancellationToken token) => DeleteAsync($"{ServiceRoutes.FleetPolicies}/{id}", token);

    public async Task<FleetGroup> SaveFleetGroupAsync(FleetGroup group, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync(ServiceRoutes.FleetGroups, group, ClientJsonContext.Default.FleetGroup, token);
        await EnsureSuccessAsync(response, token);

        return await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.FleetGroup, token)
            ?? throw new InvalidDataException("Missing workstation group.");
    }

    public Task DeleteFleetGroupAsync(Guid id, CancellationToken token) => DeleteAsync($"{ServiceRoutes.FleetGroups}/{id}", token);

    public async Task<FleetArchivePage> BrowseFleetArchiveAsync(FleetArchiveQuery query, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(ServiceRoutes.FleetArchive, query, ClientJsonContext.Default.FleetArchiveQuery, token);
        await EnsureSuccessAsync(response, token);

        return await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.FleetArchivePage, token)
            ?? throw new InvalidDataException("Missing archive page.");
    }

    public Task ClearFleetStorageAsync(CancellationToken token) => DeleteAsync(ServiceRoutes.FleetStorage, token);

    public async Task ConfigureFleetRolesAsync(FleetManagementOptions options, CancellationToken token)
    {
        using var response = await http.PutAsJsonAsync(ServiceRoutes.FleetRoles, options, ClientJsonContext.Default.FleetManagementOptions, token);
        await EnsureSuccessAsync(response, token);
    }

    public async Task<EnrollmentInvitation> CreateEnrollmentInvitationAsync(CancellationToken token)
    {
        using var response = await http.PostAsync(ServiceRoutes.EnrollmentInvitation, null, token);
        await EnsureSuccessAsync(response, token);

        return await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.EnrollmentInvitation, token)
            ?? throw new InvalidDataException("No enrollment invitation returned.");
    }

    public Task CancelEnrollmentInvitationAsync(CancellationToken token) => DeleteAsync(ServiceRoutes.EnrollmentInvitation, token);

    public async Task<FleetEndpoint[]> DiscoverFleetManagersAsync(CancellationToken token)
    {
        using var response = await http.PostAsync(ServiceRoutes.ManagerDiscovery, null, token);
        await EnsureSuccessAsync(response, token);

        return await response.Content.ReadFromJsonAsync(ClientJsonContext.Default.FleetEndpointArray, token)
            ?? throw new InvalidDataException("No discovery result returned.");
    }

    public async Task RequestFleetEnrollmentAsync(EnrollmentRequest enrollment, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(ServiceRoutes.FleetEnrollment, enrollment, ClientJsonContext.Default.EnrollmentRequest, token);
        await EnsureSuccessAsync(response, token);
    }

    public Task ConfirmManagerAsync(Guid linkId, CancellationToken token) => PostAsync($"{ServiceRoutes.FleetEnrollment}/{linkId}/confirm", token);
    public Task ApproveWorkstationAsync(Guid linkId, CancellationToken token) => PostAsync($"{ServiceRoutes.FleetWorkstations}/{linkId}/approve", token);
    public Task RevokeWorkstationAsync(Guid linkId, CancellationToken token) => DeleteAsync($"{ServiceRoutes.FleetWorkstations}/{linkId}", token);
    public Task LeaveFleetAsync(Guid linkId, CancellationToken token, bool restore = false) => DeleteAsync($"{ServiceRoutes.FleetEnrollment}/{linkId}?restore={restore}", token);

    public async Task SetManagerPermissionsAsync(Guid linkId, FleetPermissions permissions, CancellationToken token, Guid[]? approvedBindings = null)
    {
        using var response = await http.PutAsJsonAsync($"{ServiceRoutes.FleetEnrollment}/{linkId}/permissions",
            new ManagerAccess(permissions, approvedBindings), ClientJsonContext.Default.ManagerAccess, token);

        await EnsureSuccessAsync(response, token);
    }
}
