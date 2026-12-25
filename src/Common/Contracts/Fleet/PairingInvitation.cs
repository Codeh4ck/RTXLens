using System.Globalization;
using System.Text;

namespace RTXLens.Contracts.Fleet;

public sealed record PairingInvitation(string Host, int Port, string Fingerprint, string Secret)
{
    private const string Prefix = "RTXLENS";

    public static bool IsHost(string? host) => host is { Length: > 0 and <= 253 }
        && Uri.CheckHostName(host) != UriHostNameType.Unknown && !host.Any(char.IsControl);

    public static bool IsKey(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    public static string Encode(string host, int port, string fingerprint, string secret)
    {
        var address = Convert.ToBase64String(Encoding.UTF8.GetBytes(host));
        return FormattableString.Invariant($"{Prefix}.{fingerprint}.{address}.{port}.{secret}");
    }

    public static PairingInvitation Parse(string? code)
    {
        if (code?.Trim().Split('.') is [Prefix, var key, { Length: <= 1024 } encoded, var value, var token]
            && IsKey(key) && IsKey(token)
            && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535)
        {
            Span<byte> bytes = stackalloc byte[768];
            if (Convert.TryFromBase64String(encoded, bytes, out var length))
            {
                var host = Encoding.UTF8.GetString(bytes[..length]);
                if (IsHost(host))
                {
                    return new(host, port, key, token);
                }
            }
        }

        throw new ArgumentException("Paste a complete RTX Lens invitation.");
    }

    public override string ToString() => "RTX Lens invitation";
}
