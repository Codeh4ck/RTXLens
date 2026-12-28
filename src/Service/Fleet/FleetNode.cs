using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using RTXLens.Contracts.Configuration;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode : IAsyncDisposable
{
    private readonly Lock _fleetStateLock = new();
    private readonly FleetIdentity _identity;
    private readonly FleetReceipts _receipts;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _name;
    private readonly Guid _id;
    private readonly FleetTelemetrySource _telemetry;
    private readonly WorkstationActions _actions;
    private readonly Task _server;
    private readonly Task _agent;
    private readonly SemaphoreSlim _agentDeploymentSemaphoreSlim = new(1, 1);
    private readonly SemaphoreSlim _agentWakeSemaphoreSlim = new(0, 1);
    private readonly Dictionary<Guid, TcpClient> _sessions = [];
    private readonly TcpListener? _listener;
    private readonly Dictionary<Guid, DateTimeOffset> _lastSeen = [];

    private CancellationTokenSource? _outbound;
    private FleetConnection _connection = FleetConnection.Offline;
    private FleetState State => _identity.State;
    private byte[]? _secret;
    private DateTimeOffset _expiry;
    private Guid _pairingWindow;
    private CancellationTokenSource? _advertising;
    private Task _advertisement = Task.CompletedTask;
    private FleetManagementOptions _options;

    private volatile string? _issue;

    public FleetNode(FleetManagementOptions options, string path, Guid id, string name, FleetTelemetrySource telemetry, WorkstationActions actions)
    {
        _options = options;
        _name = name;
        _id = id;
        _telemetry = telemetry;
        _actions = actions;
        _identity = new FleetIdentity(path, id);
        _receipts = new FleetReceipts(Path.ChangeExtension(path, ".receipts.sqlite"));

        if (options is { Enabled: true, ManagerEnabled: true })
        {
            InitializeArchive(Path.ChangeExtension(path, ".sqlite"));

            try
            {
                _listener = TcpListener.Create(options.Port);
                _listener.Start(32);
            }
            catch (SocketException)
            {
                _listener?.Stop();
                _listener = null;
                _issue = $"Could not listen on TCP port {options.Port}. Check the port and try again.";
            }
        }

        _server = _listener is null ? Task.CompletedTask : ListenAsync(_listener, _stop.Token);
        _agent = ReconnectAsync(_stop.Token);
    }

    public void SetAgentEnabled(bool enabled)
    {
        using (_fleetStateLock.EnterScope())
        {
            _options = _options with { AgentEnabled = enabled };
            if (!enabled)
            {
                _outbound?.Cancel();
                _connection = FleetConnection.Offline;
            }
        }

        WakeAgent();
    }

    private bool Inviting => _secret is not null && _expiry > DateTimeOffset.UtcNow;

    public FleetStatus Status()
    {
        using (_fleetStateLock.EnterScope())
        {
            ExpireRequests();

            return new FleetStatus(_options, _name)
            {
                Listening = _listener is not null && !_server.IsCompleted,
                Issue = _issue,
                InvitationExpires = Inviting ? _expiry : null,
                Fingerprint = _identity.Fingerprint,
                Agents =
                [
                    .. State.Agents.Select(peer => peer with
                    {
                        LastSeen = _lastSeen.TryGetValue(peer.LinkId, out var seen) ? seen : peer.LastSeen,
                        Connection = peer.Connection == FleetConnection.Pending ? FleetConnection.Pending
                        : _listener is null ? FleetConnection.Paused
                        : _sessions.ContainsKey(peer.LinkId) ? FleetConnection.Connected : FleetConnection.Offline
                    })
                ],
                Manager = State.Manager is { } manager
                    ? manager with
                    {
                        Connection = !_options.AgentEnabled
                            ? FleetConnection.Paused
                            : manager.ComparisonCode is not null && manager.ApprovalExpires <= DateTimeOffset.UtcNow
                                ? FleetConnection.Rejected
                                : manager.Connection == FleetConnection.Pending &&
                                  _connection is not (FleetConnection.Rejected or FleetConnection.Incompatible)
                                    ? FleetConnection.Pending
                                    : _connection
                    }
                    : null
            };
        }
    }

    public async Task<EnrollmentInvitation> CreateEnrollmentInvitationAsync()
    {
        if (_listener is null)
        {
            throw new ArgumentException("Start the manager listener first.");
        }

        await CancelEnrollmentInvitationAsync();

        using (_fleetStateLock.EnterScope())
        {
            _secret = RandomNumberGenerator.GetBytes(32);
            _expiry = DateTimeOffset.UtcNow.AddMinutes(10);
            _pairingWindow = Guid.NewGuid();

            if (_options.DiscoveryEnabled)
            {
                _advertising = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                _advertisement = AdvertiseAsync(_advertising.Token);
            }

            var code = PairingInvitation.Encode(_options.InvitationHost(_name), _options.InvitationPort(), _identity.Fingerprint, Convert.ToHexString(_secret));

            return new EnrollmentInvitation(code, _expiry);
        }
    }

    public async Task CancelEnrollmentInvitationAsync()
    {
        using (_fleetStateLock.EnterScope())
        {
            _secret = null;
            _pairingWindow = Guid.Empty;
        }

        await StopAdvertisingAsync();
    }

    private void ExpireRequests()
    {
        var now = DateTimeOffset.UtcNow;

        if (State.Agents.Any(p => p.Connection == FleetConnection.Pending && p.ApprovalExpires <= now))
        {
            _identity.Save(State with { Agents =
                [
                    .. State.Agents.Where(p => p.Connection != FleetConnection.Pending || !(p.ApprovalExpires <= now))
                ]
            });
        }
    }

    private FleetPeer Workstation(Guid linkId) => State.Agents.SingleOrDefault(p => p.LinkId == linkId) ?? throw new ArgumentException("Unknown workstation.");

    public void RevokeWorkstation(Guid linkId)
    {
        using (_fleetStateLock.EnterScope())
        {
            RemoveWorkstation(Workstation(linkId));
        }
    }

    private void RemoveWorkstation(FleetPeer peer)
    {
        EndExchange(peer.LinkId);
        _identity.Save(State with { Agents = [.. State.Agents.Where(p => p != peer)] });

        _lastSeen.Remove(peer.LinkId);
        _reports.Remove(peer.LinkId);
        _archive?.Forget(peer.LinkId);

        _activity.RemoveAll(item => item.LinkId == peer.LinkId);

        if (_sessions.Remove(peer.LinkId, out var session))
        {
            session.Dispose();
        }
    }

    public void ApproveWorkstation(Guid linkId)
    {
        using (_fleetStateLock.EnterScope())
        {
            ExpireRequests();

            var peer = Workstation(linkId);
            if (peer.Connection == FleetConnection.Pending)
            {
                ReplaceAgent(peer with { Connection = FleetConnection.Offline, ComparisonCode = null, ApprovalExpires = null });
            }
        }
    }

    public void ConfirmManager(Guid linkId)
    {
        using (_fleetStateLock.EnterScope())
        {
            var manager = EnrolledManager(linkId);
            if (manager.ComparisonCode is null || manager.ApprovalExpires <= DateTimeOffset.UtcNow)
            {
                throw new ArgumentException("Pairing expired. Cancel and try again.");
            }

            _identity.Save(State with { Manager = manager with { ComparisonCode = null, ApprovalExpires = null } });
            _connection = FleetConnection.Pending;
        }

        WakeAgent();
    }

    private FleetPeer EnrolledManager(Guid linkId) => State.Manager is { } manager && manager.LinkId == linkId
        ? manager
        : throw new ArgumentException("The enrolled manager changed. Refresh first.");

    public void SetManagerPermissions(Guid linkId, FleetPermissions permissions, Guid[]? approvedBindings)
    {
        if ((permissions & ~FleetPermissions.All) != 0)
        {
            throw new ArgumentException("Unknown fleet permission.");
        }

        using (_fleetStateLock.EnterScope())
        {
            var manager = EnrolledManager(linkId);
            if (manager.Connection == FleetConnection.Pending)
            {
                throw new ArgumentException("Finish pairing before changing permissions.");
            }

            var selected = permissions.HasFlag(FleetPermissions.ApprovedActions) ? approvedBindings ?? [] : [];
            if (selected.Length > 32 || (selected.Length > 0 && selected.Except(_actions.Safeguards().Select(item => item.Id)).Any()))
            {
                throw new ArgumentException("Refresh the saved Safeguard+ actions before granting access.");
            }

            _identity.Save(State with { Manager = manager with { Permissions = permissions, ApprovedBindings = selected } });
            _outbound?.Cancel();
        }

        WakeAgent();
    }

    [SuppressMessage("ReSharper", "MethodHasAsyncOverload")]
    public async Task LeaveFleetAsync(Guid linkId, CancellationToken token, bool restore = false)
    {
        FleetPeer manager;

        using (_fleetStateLock.EnterScope())
        {
            manager = EnrolledManager(linkId);
            _outbound?.Cancel();
        }

        await _agentDeploymentSemaphoreSlim.WaitAsync(token);

        try
        {
            await _actions.ReleaseSettingsAsync(linkId, restore, token);

            using (_fleetStateLock.EnterScope())
            {
                _identity.Save(State with { Manager = null });
                _receipts.Forget(linkId);
                _outbound?.Cancel();
            }
        }
        finally
        {
            _agentDeploymentSemaphoreSlim.Release();
        }

        WakeAgent();
        await NotifyLeaveAsync(manager, token);
    }

    private void ReplaceAgent(FleetPeer peer) =>
        _identity.Save(State with { Agents = [.. State.Agents.Select(p => p.LinkId == peer.LinkId ? peer : p)] });

    private async Task AdvertiseAsync(CancellationToken token)
    {
        try
        {
            await FleetDiscovery.AdvertiseAsync(_name, _options.Port, _identity.Fingerprint, _pairingWindow, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {

        }
        catch (Exception error) when (error is SocketException or System.Net.NetworkInformation.NetworkInformationException)
        {
            _issue = "LAN search unavailable. Use a private invitation.";
        }
    }

    private async Task StopAdvertisingAsync()
    {
        if (_advertising is { } advertising)
        {
            await advertising.CancelAsync();
            await _advertisement;

            using (_fleetStateLock.EnterScope())
            {
                _advertising = null;
            }

            advertising.Dispose();

            _issue = null;
        }
    }

    private static bool ConnectionError(Exception error) => error is IOException or SocketException or System.Net.NetworkInformation.NetworkInformationException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException or InvalidDataException or JsonException or CryptographicException;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await StopAdvertisingAsync();

        await Task.WhenAll(_server, _agent);

        _listener?.Stop();

        _stop.Dispose();
        _agentDeploymentSemaphoreSlim.Dispose();
        _agentWakeSemaphoreSlim.Dispose();
        _receipts.Dispose();
        _archive?.Dispose();
        _identity.Dispose();
    }
}
