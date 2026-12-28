using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using RTXLens.Contracts.Fleet;

namespace RTXLens.Service.Fleet;

internal enum SessionMessageKind
{
    Unknown,
    RequestEnrollment,
    OpenSession,
    Heartbeat,
    Leave,
    PendingApproval,
    Connected,
    Rejected,
    Left,
    Incompatible,
    BeginLanPairing,
    Challenge,
    Reveal
}

internal sealed record FleetReaction(DateTimeOffset Timestamp, string Description);

internal sealed record FleetSessionMessage(SessionMessageKind Kind, Guid MachineId, string Name, Guid LinkId, FleetPermissions Permissions = FleetPermissions.None, string? Secret = null)
{
    public Guid PairingWindow { get; init; }
    public Guid Challenge { get; init; }
    public Guid? CheckOutcome { get; init; }
    public Guid? ReceiptId { get; init; }
    public CommandOutcome? Receipt { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public WorkstationDeployment? Deployment { get; init; }
    public DeploymentResult? DeploymentResult { get; init; }
    public WorkstationCommand? Command { get; init; }
    public WorkstationResult? Result { get; init; }
    public bool IncludeDetails { get; init; }
    public string? InspectionGpuId { get; init; }
    public FleetTelemetry? Telemetry { get; init; }
    public FleetIncident[]? History { get; init; }
    public FleetStationState? Station { get; init; }
    public FleetReaction[]? Reactions { get; init; }
    public DateTimeOffset HistorySince { get; init; }
    public DateTimeOffset ReactionsSince { get; init; }
    public bool Pulse { get; init; }
    public string? Nonce { get; init; }
    public int Minimum { get; init; }
    public int Maximum { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Compatible => Minimum is > 0 and <= FleetProtocol.Version && Maximum >= FleetProtocol.Version;
}

internal static class FleetProtocol
{
    public const int Version = 1;
    private const int MaxTelemetryBytes = 512 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static bool ValidCertificate(X509Certificate? certificate) =>
        certificate is X509Certificate2 cert && cert.NotBefore <= DateTime.Now && cert.NotAfter > DateTime.Now;

    public static async Task<SslStream> ConnectAsync(TcpClient client, FleetIdentity identity, string host, int port, string expectedPin, CancellationToken token)
    {
        await client.ConnectAsync(host, port, token);

        var stream = new SslStream(client.GetStream(), false, (_, remote, _, _) =>
            remote is X509Certificate2 cert && ValidCertificate(cert) && FleetIdentity.Pin(cert) == expectedPin);

        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                ClientCertificates = [identity.Certificate],
                LocalCertificateSelectionCallback = (_, _, _, _, _) => identity.Certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowRenegotiation = false,
                AllowTlsResume = false
            }, token);

            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    extension(SslStream stream)
    {
        public async Task SendAsync(FleetSessionMessage message, CancellationToken token)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message with { Minimum = Version, Maximum = Version }, AppJsonContext.Default.FleetSessionMessage);
            if (bytes.Length > (message.Kind is SessionMessageKind.Heartbeat or SessionMessageKind.Connected ? MaxTelemetryBytes : 4096))
            {
                throw new InvalidDataException("Fleet message exceeds its size limit.");
            }

            var frame = new byte[bytes.Length + 4];

            BinaryPrimitives.WriteInt32BigEndian(frame, bytes.Length);
            bytes.CopyTo(frame, 4);

            await stream.WriteAsync(frame, token);
        }

        public async Task<FleetSessionMessage> ReceiveAsync(CancellationToken token, bool enrolled = false)
        {
            var prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, token);

            var count = BinaryPrimitives.ReadInt32BigEndian(prefix);
            if (count <= 0 || count > (enrolled ? MaxTelemetryBytes : 4096))
            {
                throw new InvalidDataException("Invalid fleet frame length.");
            }

            var bytes = new byte[count];
            await stream.ReadExactlyAsync(bytes, token);

            var message = JsonSerializer.Deserialize(bytes, AppJsonContext.Default.FleetSessionMessage);

            if (message is not { Name.Length: > 0 and <= 128 } || message.Name.Any(char.IsControl)
                                                               || message.MachineId == Guid.Empty
                                                               || (message.Permissions & ~FleetPermissions.All) != 0)
            {
                throw new InvalidDataException("Invalid fleet message.");
            }

            return message;
        }
    }
}
