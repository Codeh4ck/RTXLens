using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    private static string Commitment(string agent, string manager, Guid link, string nonce) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"RTX-LAN-1|{agent}|{manager}|{link:N}|{nonce}")));

    private static string Comparison(string commitment, string nonce, string challenge)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes($"RTX-compare-1|{commitment}|{nonce}|{challenge}"));
        return (BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private async Task<string> StartLanPairingAsync(SslStream stream, Guid link, string pin, Guid window, CancellationToken token)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var commitment = Commitment(_identity.Fingerprint, pin, link, nonce);

        var request = new FleetSessionMessage(SessionMessageKind.BeginLanPairing, _id, _name, link)
        {
            PairingWindow = window, Nonce = commitment
        };

        await stream.SendAsync(request, token);

        var response = await stream.ReceiveAsync(token);
        if (!response.Compatible || response.Kind != SessionMessageKind.Challenge || response.LinkId != link
            || response.MachineId == _id || response.Nonce is not { } challenge || !PairingInvitation.IsKey(challenge))
        {
            throw new ArgumentException("LAN pairing unavailable. Start pairing on the manager and search the LAN again.");
        }

        await stream.SendAsync(request with { Kind = SessionMessageKind.Reveal, Nonce = nonce }, token);
        return Comparison(commitment, nonce, challenge);
    }

    private async Task AcceptLanPairingAsync(SslStream stream, FleetSessionMessage request, string pin, IPAddress address, CancellationToken token)
    {
        if (!request.Compatible || request.MachineId == _id || request.LinkId == Guid.Empty || pin == _identity.Fingerprint
            || request.Nonce is not { } commitment || !PairingInvitation.IsKey(commitment) || !FleetDiscovery.IsLocal(address))
        {
            return;
        }

        using (_fleetStateLock.EnterScope())
        {
            ExpireRequests();

            if (!Inviting || !_options.DiscoveryEnabled || request.PairingWindow != _pairingWindow || request.PairingWindow == Guid.Empty || AlreadyRegistered(request, pin))
            {
                return;
            }

            _secret = null;
            _advertising?.Cancel();
        }

        var challenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var response = new FleetSessionMessage(SessionMessageKind.Challenge, _id, _name, request.LinkId);

        await stream.SendAsync(response with { Nonce = challenge }, token);

        var reveal = await stream.ReceiveAsync(token);

        if (reveal.Nonce is not { } nonce || !PairingInvitation.IsKey(nonce)
            || reveal != (request with { Kind = SessionMessageKind.Reveal, Nonce = nonce })
            || commitment != Commitment(pin, _identity.Fingerprint, request.LinkId, nonce))
        {
            return;
        }

        using (_fleetStateLock.EnterScope())
        {
            if (_pairingWindow != request.PairingWindow || _expiry <= DateTimeOffset.UtcNow || AlreadyRegistered(request, pin))
            {
                return;
            }

            AddPending(request, pin, address.ToString(), Comparison(commitment, nonce, challenge));
        }

        await stream.SendAsync(response with { Kind = SessionMessageKind.PendingApproval }, token);
    }

    private bool AlreadyRegistered(FleetSessionMessage message, string pin) =>
        State.Agents.Any(p => p.MachineId == message.MachineId || p.LinkId == message.LinkId || p.Fingerprint == pin);

    private void AddPending(FleetSessionMessage message, string pin, string host, string? comparison)
    {
        var pending = new FleetPeer(message.LinkId, message.MachineId, message.Name, host, 0, pin, FleetPermissions.Monitor, FleetConnection.Pending)
        {
            ComparisonCode = comparison,
            ApprovalExpires = DateTimeOffset.UtcNow.AddMinutes(10)
        };

        _identity.Save(State with { Agents = [.. State.Agents, pending] });

        _secret = null;
        _pairingWindow = Guid.Empty;

        _advertising?.Cancel();
    }
}
