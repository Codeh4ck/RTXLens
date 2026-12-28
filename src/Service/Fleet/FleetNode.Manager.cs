using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private async Task ListenAsync(TcpListener listener, CancellationToken token)
    {
        var clients = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                clients.RemoveAll(task => task.IsCompleted);

                if (clients.Count >= 128)
                {
                    client.Dispose();
                    continue;
                }

                clients.Add(ServeAsync(client, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (SocketException)
        {
            _issue = "The fleet listener stopped. Check and save manager network settings.";
        }
        finally
        {
            listener.Stop();
            await Task.WhenAll(clients);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using var connection = client;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(FleetProtocol.Timeout);

        var link = Guid.Empty;
        try
        {
            await using var stream = new SslStream(client.GetStream(), false, (_, remote, _, _) => FleetProtocol.ValidCertificate(remote));

            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _identity.Certificate,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowRenegotiation = false,
                AllowTlsResume = false
            }, timeout.Token);

            if (stream.RemoteCertificate is not X509Certificate2 certificate || client.Client.RemoteEndPoint is not IPEndPoint endpoint)
            {
                return;
            }

            var pin = FleetIdentity.Pin(certificate);
            while (!token.IsCancellationRequested)
            {
                var message = await stream.ReceiveAsync(timeout.Token, link != Guid.Empty);
                if (link != Guid.Empty && (message.LinkId != link || message.Kind != SessionMessageKind.Heartbeat))
                {
                    return;
                }

                var address = endpoint.Address.IsIPv4MappedToIPv6 ? endpoint.Address.MapToIPv4() : endpoint.Address;
                if (message.Kind == SessionMessageKind.BeginLanPairing)
                {
                    await AcceptLanPairingAsync(stream, message, pin, address, timeout.Token);
                    return;
                }

                SessionMessageKind outcome;
                WorkstationDeployment? deployment = null;
                WorkstationCommand? command = null;
                Guid? check = null;
                DateTimeOffset? expires = null;

                var details = false;
                string? gpuId = null;
                DateTimeOffset historySince = default, reactionsSince = default;

                using (_fleetStateLock.EnterScope())
                {
                    outcome = Authorize(message, pin, address.ToString(), client);

                    if (outcome == SessionMessageKind.Connected)
                    {
                        link = message.LinkId;
                        if (message.Kind == SessionMessageKind.Heartbeat)
                        {
                            command = ExchangeCommand(message);

                            if (command is not null)
                            {
                                expires = _exchanges[link].ExpiresAt;
                            }

                            check = Reconcile(message, command is null);
                            deployment = ExchangeDeployment(message, command is null && check is null);
                        }

                        var report = _reports[link];
                        var cutoff = Cutoff;

                        historySince = report.LastIncident > cutoff ? report.LastIncident : cutoff;
                        reactionsSince = report.LastReaction > cutoff ? report.LastReaction : cutoff;
                        details = report.DetailsUntil > DateTimeOffset.UtcNow;
                        gpuId = details ? report.InspectionGpuId : null;
                    }
                }

                await stream.SendAsync(new FleetSessionMessage(outcome, _id, _name, message.LinkId)
                {
                    CheckOutcome = check,
                    ExpiresAt = expires,
                    IncludeDetails = details,
                    InspectionGpuId = gpuId,
                    Deployment = deployment,
                    Command = command,
                    Challenge = message.Challenge,
                    HistorySince = historySince,
                    ReactionsSince = reactionsSince
                }, timeout.Token);

                if (outcome != SessionMessageKind.Connected)
                {
                    return;
                }

                timeout.CancelAfter(FleetProtocol.Timeout);
            }
        }
        catch (Exception error) when (ConnectionError(error) || error is UnauthorizedAccessException)
        {
        }
        finally
        {
            using (_fleetStateLock.EnterScope())
            {
                if (_sessions.GetValueOrDefault(link) == client)
                {
                    EndExchange(link);

                    _sessions.Remove(link);

                    if (_reports[link].ReceivedAt != default)
                    {
                        _lastSeen[link] = _reports[link].ReceivedAt;
                    }

                    SaveCheckpoint(link, _reports[link], DateTimeOffset.UtcNow);

                    _reports[link].Latest = null;
                    _reports[link].Trend.Clear();

                    RecordActivity(link, "Disconnected");
                }
            }
        }
    }

    private SessionMessageKind Authorize(FleetSessionMessage message, string pin, string host, TcpClient client)
    {
        if (!message.Compatible)
        {
            return SessionMessageKind.Incompatible;
        }

        if (message.MachineId == _id || message.LinkId == Guid.Empty || pin == _identity.Fingerprint)
        {
            return SessionMessageKind.Rejected;
        }

        if (message.Kind == SessionMessageKind.RequestEnrollment)
        {
            ExpireRequests();

            Span<byte> presented = stackalloc byte[32];

            if (!Inviting || message.Secret is not { Length: 64 } code
                || Convert.FromHexString(code, presented, out _, out _) != System.Buffers.OperationStatus.Done
                || !CryptographicOperations.FixedTimeEquals(presented, _secret)
                || AlreadyRegistered(message, pin))
            {
                return SessionMessageKind.Rejected;
            }

            AddPending(message, pin, host, null);
            return SessionMessageKind.PendingApproval;
        }

        var peer = State.Agents.SingleOrDefault(p => p.LinkId == message.LinkId);
        if (peer is null || peer.MachineId != message.MachineId || peer.Fingerprint != pin)
        {
            return SessionMessageKind.Rejected;
        }

        switch (message.Kind)
        {
            case SessionMessageKind.Leave:
                RemoveWorkstation(peer);
                return SessionMessageKind.Left;
            case SessionMessageKind.Heartbeat:
                if (_sessions.GetValueOrDefault(peer.LinkId) != client)
                {
                    return SessionMessageKind.Rejected;
                }

                AcceptReport(peer, message);
                return SessionMessageKind.Connected;
        }

        if (message.Kind != SessionMessageKind.OpenSession)
        {
            return SessionMessageKind.Rejected;
        }

        if (peer.Connection == FleetConnection.Pending)
        {
            return peer.ApprovalExpires <= DateTimeOffset.UtcNow ? SessionMessageKind.Rejected : SessionMessageKind.PendingApproval;
        }

        if (peer.Permissions != message.Permissions || peer.Host != host)
        {
            ReplaceAgent(peer with { Permissions = message.Permissions, Host = host });
        }

        _lastSeen[peer.LinkId] = DateTimeOffset.UtcNow;

        if (_sessions.Remove(peer.LinkId, out var prior))
        {
            EndExchange(peer.LinkId);
            prior.Dispose();
        }

        BeginMonitoring(peer, message.Permissions);
        _sessions.Add(peer.LinkId, client);

        return SessionMessageKind.Connected;
    }
}
