using System.Net.Sockets;
using System.Security.Authentication;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    public async Task RequestEnrollmentAsync(EnrollmentRequest request, CancellationToken token)
    {
        if (State.Manager is not null)
        {
            throw new ArgumentException("Leave the current manager first.");
        }

        var lan = request.LanFingerprint is not null;
        var invitation = lan ? null : PairingInvitation.Parse(request.Invitation);
        var pin = invitation?.Fingerprint ?? request.LanFingerprint;
        var host = invitation?.Host ?? request.Host;
        var port = invitation?.Port ?? request.Port;

        if (host is null || !PairingInvitation.IsHost(host) || port is < 1 or > 65535)
        {
            throw new ArgumentException("Enter a manager hostname or IP address and a valid port.");
        }

        if (pin is null || !PairingInvitation.IsKey(pin) || pin == _identity.Fingerprint
            || (lan && (request.PairingWindow == Guid.Empty || !System.Net.IPAddress.TryParse(host, out var address)
                                                            || !FleetDiscovery.IsLocal(address))))
        {
            throw new ArgumentException("Select another PC from the LAN search results.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));

        using var client = new TcpClient();
        var link = Guid.NewGuid();

        try
        {
            await using var stream = await FleetProtocol.ConnectAsync(client, _identity, host, port, pin, timeout.Token);

            string? comparison = null;
            if (invitation is null)
            {
                comparison = await StartLanPairingAsync(stream, link, pin, request.PairingWindow, timeout.Token);
            }
            else
            {
                await stream.SendAsync(new FleetSessionMessage(SessionMessageKind.RequestEnrollment, _id, _name, link,
                    FleetPermissions.Monitor, invitation.Secret), timeout.Token);
            }

            var reply = await stream.ReceiveAsync(timeout.Token);
            if (!reply.Compatible || reply.Kind == SessionMessageKind.Incompatible)
            {
                throw new ArgumentException("These RTX Lens versions are incompatible.");
            }

            if (reply.Kind != SessionMessageKind.PendingApproval || reply.LinkId != link || reply.MachineId == _id)
            {
                throw new ArgumentException("Invitation rejected. Check existing registrations and request a new invitation.");
            }

            using (_fleetStateLock.EnterScope())
            {
                var manager = new FleetPeer(link, reply.MachineId, reply.Name, host, port, pin, FleetPermissions.Monitor, FleetConnection.Pending)
                {
                    ComparisonCode = comparison, ApprovalExpires = DateTimeOffset.UtcNow.AddMinutes(10)
                };

                _identity.Save(State with { Manager = manager });
                _connection = FleetConnection.Pending;
            }

            WakeAgent();
        }
        catch (AuthenticationException)
        {
            throw new ArgumentException("Could not verify the manager certificate. Check the invitation and address.");
        }
        catch (Exception error) when (ConnectionError(error) && !token.IsCancellationRequested)
        {
            throw new ArgumentException("Could not reach the manager. Check the address, TCP port and firewall.");
        }
    }

    private async Task NotifyLeaveAsync(FleetPeer manager, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));

        using var client = new TcpClient();
        try
        {
            await using var stream = await FleetProtocol.ConnectAsync(client, _identity, manager.Host, manager.Port, manager.Fingerprint, timeout.Token);

            await stream.SendAsync(new FleetSessionMessage(SessionMessageKind.Leave, _id, _name, manager.LinkId), timeout.Token);
            await stream.ReceiveAsync(timeout.Token);
        }
        catch (Exception error) when (ConnectionError(error))
        {
        }
    }

    private void WakeAgent()
    {
        if (_agentWakeSemaphoreSlim.CurrentCount == 0)
        {
            _agentWakeSemaphoreSlim.Release();
        }
    }

    private async Task ReconnectAsync(CancellationToken token)
    {
        var delay = 1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                FleetPeer? manager;
                using (_fleetStateLock.EnterScope())
                {
                    manager = _options.AgentEnabled ? State.Manager : null;
                }

                if (manager is null || manager.ComparisonCode is not null)
                {
                    await _agentWakeSemaphoreSlim.WaitAsync(token);
                    continue;
                }

                using var client = new TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);

                using (_fleetStateLock.EnterScope())
                {
                    if (!_options.AgentEnabled || State.Manager != manager)
                    {
                        continue;
                    }

                    _outbound = timeout;

                    if (_connection == FleetConnection.Offline)
                    {
                        _connection = FleetConnection.Connecting;
                    }
                }

                var result = FleetConnection.Offline;
                try
                {
                    timeout.CancelAfter(FleetProtocol.Timeout);

                    await using var stream = await FleetProtocol.ConnectAsync(client, _identity, manager.Host, manager.Port, manager.Fingerprint, timeout.Token);

                    var approved = manager.Permissions.HasFlag(FleetPermissions.Monitor | FleetPermissions.ApprovedActions)
                                   && manager.ApprovedBindings.Length > 0
                        ? _actions.Safeguards()
                            .Where(a => manager.ApprovedBindings.Contains(a.Id)
                                        && (a.Simulation || manager.Permissions.HasFlag(FleetPermissions.Shutdown | FleetPermissions.LimitPower)))
                            .ToArray()
                        : [];

                    using var reports = _telemetry.OpenReports(manager.Permissions, approved);
                    var message = new FleetSessionMessage(SessionMessageKind.OpenSession, _id, _name, manager.LinkId, manager.Permissions);

                    while (true)
                    {
                        var sent = System.Diagnostics.Stopwatch.GetTimestamp();
                        await stream.SendAsync(message, timeout.Token);
                        var reply = await stream.ReceiveAsync(timeout.Token, enrolled: message.Kind == SessionMessageKind.Heartbeat);

                        if (!reply.Compatible || reply.Kind == SessionMessageKind.Incompatible)
                        {
                            result = FleetConnection.Incompatible;
                            break;
                        }

                        if (reply.MachineId != manager.MachineId || reply.LinkId != manager.LinkId || reply.Kind != SessionMessageKind.Connected)
                        {
                            result = reply.Kind == SessionMessageKind.PendingApproval && reply.LinkId == manager.LinkId &&
                                     reply.MachineId == manager.MachineId
                                ? FleetConnection.Pending
                                : FleetConnection.Rejected;

                            break;
                        }

                        using (_fleetStateLock.EnterScope())
                        {
                            if (!_options.AgentEnabled || manager != State.Manager)
                            {
                                break;
                            }

                            if (manager.Connection == FleetConnection.Pending)
                            {
                                manager = manager with { Connection = FleetConnection.Connected, ApprovalExpires = null };
                                _identity.Save(State with { Manager = manager });
                            }

                            _connection = FleetConnection.Connected;
                        }

                        delay = 1;
                        timeout.CancelAfter(FleetProtocol.Timeout);

                        WorkstationResult? resultMessage = null;
                        DeploymentResult? deploymentResult = null;
                        CommandOutcome? receipt = null;

                        if (reply.CheckOutcome is { } check)
                        {
                            using (_fleetStateLock.EnterScope())
                            {
                                receipt = _receipts.Find(manager.LinkId, check);
                            }
                        }
                        else if (reply.Command is { } command)
                        {
                            if (message.Kind != SessionMessageKind.Heartbeat || reply.Challenge != message.Challenge
                                                                             || System.Diagnostics.Stopwatch.GetElapsedTime(sent) >= ReportLifetime)
                            {
                                throw new InvalidDataException("Stale workstation request.");
                            }

                            resultMessage = await ExecuteOnceAsync(manager, command, reply.ExpiresAt, timeout.Token);
                        }
                        else if (reply.Deployment is { } deployment)
                        {
                            if (message.Kind != SessionMessageKind.Heartbeat
                                || reply.Challenge != message.Challenge
                                || System.Diagnostics.Stopwatch.GetElapsedTime(sent) >= ReportLifetime)
                            {
                                throw new InvalidDataException("Stale deployment request.");
                            }

                            await _agentDeploymentSemaphoreSlim.WaitAsync(timeout.Token);

                            try
                            {
                                using (_fleetStateLock.EnterScope())
                                {
                                    if (!_options.AgentEnabled || manager != State.Manager)
                                    {
                                        throw new InvalidDataException("Agent enrollment changed.");
                                    }
                                }

                                deploymentResult = await _actions.ApplyDeploymentAsync(manager, deployment, _telemetry, timeout.Token);
                            }
                            finally
                            {
                                _agentDeploymentSemaphoreSlim.Release();
                            }
                        }
                        else if (message.Kind == SessionMessageKind.Heartbeat && !reports.More)
                        {
                            await _telemetry.WaitForUpdateAsync(timeout.Token);
                        }

                        message = reports.Next(message, reply, resultMessage, timeout.Token) with
                        {
                            DeploymentResult = deploymentResult, ReceiptId = reply.CheckOutcome, Receipt = receipt
                        };
                    }
                }
                catch (Exception error) when (ConnectionError(error) || error is UnauthorizedAccessException)
                {

                }
                finally
                {
                    using (_fleetStateLock.EnterScope())
                    {
                        _outbound = null;
                        if (_options.AgentEnabled && manager == State.Manager)
                        {
                            _connection = result;
                        }
                    }
                }

                if (result == FleetConnection.Rejected)
                {
                    await _agentWakeSemaphoreSlim.WaitAsync(token);
                }
                else
                {
                    if (result == FleetConnection.Pending)
                    {
                        delay = 2;
                    }

                    var changed = await _agentWakeSemaphoreSlim.WaitAsync(TimeSpan.FromSeconds(delay), token);
                    delay = changed ? 1 : Math.Min(delay * 2, 60);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }
}
