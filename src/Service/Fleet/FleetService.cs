using System.Threading.Channels;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;
using RTXLens.Core.Configuration;
using RTXLens.Service.Configuration;
using RTXLens.Service.Services;

namespace RTXLens.Service.Fleet;

internal sealed class FleetService(IRuntimeConfiguration configuration, RuntimeConfigurationFile file,
    HardwareInventoryService inventory, FleetTelemetrySource telemetry, WorkstationActions actions, ILogger<FleetService> logger) : BackgroundService
{
    private readonly SemaphoreSlim _fleetControlSemaphoreSlim = new(1, 1);
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);

    private FleetManagementOptions? _active;
    private FleetNode? _node;
    private DateTimeOffset _renew;
    private string? _issue;

    public Task<WorkstationResult> SendWorkstationCommandAsync(Guid linkId, WorkstationCommand command, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.SendCommandAsync(linkId, command, token)), token).Unwrap();

    public Task AcknowledgeWarningAsync(Guid linkId, string episode, CancellationToken token) =>
        WithControlAsync(() => { Manager.Acknowledge(linkId, episode); return Task.CompletedTask; }, token);

    public Task<FleetDashboard> GetFleetDashboardAsync(Guid? details, CancellationToken token, string? gpuId, bool liveOnly) =>
        WithControlAsync(() => Task.FromResult(Manager.Dashboard(details, gpuId, liveOnly)), token);

    public Task<WorkstationDeployment[]> ReadDeploymentAsync(Guid id, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.ReadDeployment(id)), token);

    public Task DeployAsync(DeploymentRequest request, CancellationToken token) =>
        WithControlAsync(() => { Manager.Deploy(request); return Task.CompletedTask; }, token);

    public Task<FleetPolicy> SavePolicyAsync(FleetPolicy policy, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.SavePolicy(policy)), token);

    public Task DeletePolicyAsync(Guid id, CancellationToken token) =>
        WithControlAsync(() => { Manager.DeletePolicy(id); return Task.CompletedTask; }, token);

    public Task<FleetGroup> SaveGroupAsync(FleetGroup group, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.SaveGroup(group)), token);

    public Task DeleteGroupAsync(Guid id, CancellationToken token) =>
        WithControlAsync(() => { Manager.DeleteGroup(id); return Task.CompletedTask; }, token);

    public Task<FleetArchivePage> BrowseArchiveAsync(FleetArchiveQuery query, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.Browse(query, token)), token);

    public Task ClearStorageAsync(CancellationToken token) =>
        WithControlAsync(() => { Manager.ClearStorage(); return Task.CompletedTask; }, token);

    public Task<FleetActivityPage> GetActivityAsync(Guid linkId, long? before, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.ReadActivity(linkId, before)), token);

    public Task<FleetHistoryPage> GetHistoryAsync(Guid linkId, long? before, CancellationToken token) =>
        WithControlAsync(() => Task.FromResult(Manager.ReadHistory(linkId, before)), token);

    public Task<FleetStatus> GetFleetStatusAsync(CancellationToken token) =>
        WithControlAsync(() =>
        {
            var status = _node?.Status() ?? new FleetStatus(configuration.Current.Configuration.FleetManagement, Environment.MachineName) { Issue = _issue };

            return Task.FromResult(status.Manager is null
                ? status
                : status with
                {
                    Safeguards = actions.Safeguards(),
                    AppliedPolicy = configuration.Current.Configuration.InstalledPolicy is { } policy && policy.Link == status.Manager.LinkId
                        ? policy.Report()
                        : null
                });
        }, token);

    public Task ConfigureFleetRolesAsync(FleetManagementOptions options, CancellationToken token) =>
        WithControlAsync(async () =>
        {
            options.ValidateNetwork();

            if (options is { Enabled: true, ManagerEnabled: false, AgentEnabled: false })
            {
                throw new ArgumentException("Select a fleet role and a valid TCP port.");
            }

            await configuration.UpdateAsync(current => current with { FleetManagement = options }, token);
            await ApplyAsync(_node is null || _node.Status().Issue is not null);
        }, token);

    private FleetNode Manager => _node is not null && _active is { ManagerEnabled: true }
        ? _node : throw new ArgumentException(_issue ?? "Enable the manager role first.");

    private FleetNode Agent => _node is not null && _active is { AgentEnabled: true }
        ? _node : throw new ArgumentException(_issue ?? "Enable the agent role first.");

    public Task<EnrollmentInvitation> CreateEnrollmentInvitationAsync(CancellationToken token) =>
        WithControlAsync(() => Manager.CreateEnrollmentInvitationAsync(), token);

    public Task CancelEnrollmentInvitationAsync(CancellationToken token) =>
        WithControlAsync(() => Manager.CancelEnrollmentInvitationAsync(), token);

    public Task<FleetEndpoint[]> DiscoverFleetManagersAsync(CancellationToken token) =>
        WithControlAsync(() => Agent.DiscoverFleetManagersAsync(token), token);

    public Task RequestEnrollmentAsync(EnrollmentRequest enrollment, CancellationToken token) =>
        WithControlAsync(() => Agent.RequestEnrollmentAsync(enrollment, token), token);

    public Task ConfirmManagerAsync(Guid linkId, CancellationToken token) =>
        WithControlAsync(() => { Agent.ConfirmManager(linkId); return Task.CompletedTask; }, token);

    public Task ApproveWorkstationAsync(Guid linkId, CancellationToken token) =>
        WithControlAsync(() => { Manager.ApproveWorkstation(linkId); return Task.CompletedTask; }, token);

    public Task RevokeWorkstationAsync(Guid linkId, CancellationToken token) =>
        WithControlAsync(() => { Manager.RevokeWorkstation(linkId); return Task.CompletedTask; }, token);

    public Task EditLocalSettingAsync(LocalPolicyEdit edit, CancellationToken token) =>
        WithControlAsync(() => actions.EditLocalSettingAsync(telemetry, Agent.Status().Manager?.LinkId ??
            throw new ArgumentException("No manager is paired."), edit, token), token);

    public Task LeaveFleetAsync(Guid linkId, CancellationToken token, bool restore = false) =>
        WithControlAsync(() => Agent.LeaveFleetAsync(linkId, token, restore), token);

    public Task SetManagerPermissionsAsync(Guid linkId, FleetPermissions permissions, CancellationToken token, Guid[]? approvedBindings = null) =>
        WithControlAsync(() => { Agent.SetManagerPermissions(linkId, permissions, approvedBindings); return Task.CompletedTask; }, token);

    private Task WithControlAsync(Func<Task> operation, CancellationToken token) =>
        WithControlAsync(async () =>
        {
            await operation();
            return true;
        }, token);

    private async Task<T> WithControlAsync<T>(Func<Task<T>> operation, CancellationToken token)
    {
        await _fleetControlSemaphoreSlim.WaitAsync(token);
        try
        {
            await ApplyAsync(false);
            return await operation();
        }
        finally
        {
            _fleetControlSemaphoreSlim.Release();
        }
    }

    private async Task ApplyAsync(bool force)
    {
        var options = configuration.Current.Configuration.FleetManagement;

        switch (force)
        {
            case false when options == _active && (_node is null || DateTimeOffset.UtcNow < _renew):
                return;
            case false when _node is not null && _active is { ManagerEnabled: true } active
                                              && active with { RetentionDays = options.RetentionDays } == options
                                              && DateTimeOffset.UtcNow < _renew:
                _node.PruneStorage(options.RetentionDays);
                _active = options;
                return;
        }

        if (_node is not null && _active is { Enabled: true, ManagerEnabled: true } current
                              && current.AgentEnabled != options.AgentEnabled && (current with { AgentEnabled = options.AgentEnabled }) == options
                              && DateTimeOffset.UtcNow < _renew)
        {
            _node.SetAgentEnabled(options.AgentEnabled);
            _active = options;
            return;
        }

        _active = options;
        _issue = null;

        if (_node is not null)
        {
            await _node.DisposeAsync();
            _node = null;
        }

        if (options.Enabled && (options.ManagerEnabled || options.AgentEnabled))
        {
            try
            {
                var path = Path.Combine(Path.GetDirectoryName(file.Path)!, "fleet.dat");

                _node = new FleetNode(options, path, inventory.MachineId, Environment.MachineName, telemetry, actions);
                _renew = DateTimeOffset.UtcNow.AddDays(60);
            }
            catch (Exception error)
            {
                logger.LogError(error, "Could not start fleet networking");
                _issue = "Fleet networking could not start. Check the service log.";
            }
        }
    }

    private void Changed() => _changes.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        configuration.Changed += Changed;
        telemetry.WarningChanged += Changed;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                await _fleetControlSemaphoreSlim.WaitAsync(stoppingToken);

                try
                {
                    await ApplyAsync(false);

                    if (_node is not null)
                    {
                        if (_active is { AgentEnabled: true }
                            && configuration.Current.Configuration.InstalledPolicy is { } policy
                            && policy.Settings.Any(s => s.Binding.HasValue))
                        {
                            try
                            {
                                await _node.CheckApprovedReactionsAsync(policy, stoppingToken);
                            }
                            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                            {
                                logger.LogError(error, "Could not verify an approved policy reaction");
                            }
                        }

                        var remaining = _renew - DateTimeOffset.UtcNow;
                        if (_active is { ManagerEnabled: true } or { AgentEnabled: true })
                        {
                            try
                            {
                                _node.PruneStorage();
                            }
                            catch (IOException error)
                            {
                                logger.LogError(error, "Fleet storage cleanup failed");
                            }

                            remaining = TimeSpan.FromHours(Math.Min(1, remaining.TotalHours));
                        }

                        wake.CancelAfter(TimeSpan.FromDays(Math.Clamp(remaining.TotalDays, 0, 30)));
                    }
                }
                finally
                {
                    _fleetControlSemaphoreSlim.Release();
                }

                try
                {
                    await _changes.Reader.ReadAsync(wake.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                }
            }
        }
        finally
        {
            configuration.Changed -= Changed;
            telemetry.WarningChanged -= Changed;

            await _fleetControlSemaphoreSlim.WaitAsync(CancellationToken.None);

            try
            {
                if (_node is not null)
                {
                    await _node.DisposeAsync();
                    _node = null;
                }
            }
            finally
            {
                _fleetControlSemaphoreSlim.Release();
            }
        }
    }
}
