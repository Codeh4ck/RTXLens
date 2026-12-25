using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal sealed partial class FleetNode
{
    public Task<FleetEndpoint[]> DiscoverFleetManagersAsync(CancellationToken token) => FleetDiscovery.FindAsync(_identity.Fingerprint, token);
}

internal static class FleetDiscovery
{
    internal const int Port = 59278;
    private const string Prefix = "rtxlens/";

    internal static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.PrefixLength > 0 && OnSubnet(u, address));
    }

    private static bool OnSubnet(UnicastIPAddressInformation network, IPAddress address)
    {
        var local = network.Address.GetAddressBytes();
        var remote = address.GetAddressBytes();
        var mask = network.IPv4Mask.GetAddressBytes();

        return remote.Length == 4 && Enumerable.Range(0, 4).All(i => (local[i] & mask[i]) == (remote[i] & mask[i]));
    }

    public static async Task AdvertiseAsync(string name, int port, string fingerprint, Guid window, CancellationToken token)
    {
        using var udp = new UdpClient(Port);

        while (!token.IsCancellationRequested)
        {
            var packet = await udp.ReceiveAsync(token);
            if (packet.Buffer.Length != Prefix.Length + 32)
            {
                continue;
            }

            var query = Encoding.ASCII.GetString(packet.Buffer);
            if (query.StartsWith(Prefix, StringComparison.Ordinal)
                && Guid.TryParseExact(query[Prefix.Length..], "N", out _) && IsLocal(packet.RemoteEndPoint.Address))
            {
                var response = Encoding.ASCII.GetBytes($"{query}|{name}|{port}|{fingerprint}|{window:N}");

                await udp.SendAsync(response, packet.RemoteEndPoint, token);
            }
        }
    }

    public static async Task<FleetEndpoint[]> FindAsync(string localFingerprint, CancellationToken token)
    {
        using var udp = new UdpClient(0);
        udp.EnableBroadcast = true;

        var query = Prefix + Guid.NewGuid().ToString("N");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        var found = new HashSet<FleetEndpoint>();
        try
        {
            await udp.SendAsync(Encoding.ASCII.GetBytes(query), new IPEndPoint(IPAddress.Broadcast, Port), timeout.Token);

            while (found.Count < 32)
            {
                var packet = await udp.ReceiveAsync(timeout.Token);

                if (packet.Buffer.Length < 256 && Encoding.ASCII.GetString(packet.Buffer).Split('|') is
                                                   [var nonce, var name, var value, var pin, var window]
                                               && nonce == query && Uri.CheckHostName(name) == UriHostNameType.Dns &&
                                               int.TryParse(value, out var port)
                                               && port is > 0 and <= 65535 && PairingInvitation.IsKey(pin) && pin != localFingerprint
                                               && Guid.TryParseExact(window, "N", out var id) && id != Guid.Empty &&
                                               IsLocal(packet.RemoteEndPoint.Address))
                {
                    found.Add(new FleetEndpoint(name, packet.RemoteEndPoint.Address.ToString(), port, pin, id));
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {

        }
        catch (Exception error) when (error is SocketException or NetworkInformationException)
        {
            throw new ArgumentException("LAN search unavailable. Use a private invitation.");
        }

        return [.. found];
    }
}
