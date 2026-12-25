using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using RTXLens.Contracts.Fleet;
using RTXLens.Service.Configuration;

namespace RTXLens.Service.Fleet;

internal sealed record FleetState(Guid MachineId, byte[] PrivateKey, FleetPeer? Manager, FleetPeer[] Agents);

internal sealed class FleetIdentity : IDisposable
{
    private readonly string _path;
    public FleetState State { get; private set; }
    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }

    public FleetIdentity(string path, Guid machineId)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Fleet identity requires Windows data protection.");
        }

        _path = path;

        using var key = RSA.Create(3072);
        if (File.Exists(path))
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(path)), machineId.ToByteArray(), DataProtectionScope.CurrentUser);
            try
            {
                State = JsonSerializer.Deserialize(data, AppJsonContext.Default.FleetState) ?? throw new InvalidDataException("Invalid fleet identity.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }

            if (State.MachineId != machineId)
            {
                throw new InvalidDataException("Fleet identity belongs to another workstation.");
            }

            key.ImportPkcs8PrivateKey(State.PrivateKey, out _);
        }
        else
        {
            State = new FleetState(machineId, key.ExportPkcs8PrivateKey(), null, []);
            Save(State);
        }

        var request = new CertificateRequest($"CN=RTX Lens {machineId:N}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));

        var now = DateTimeOffset.UtcNow;

        using var issued = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(90));
        var pfx = issued.Export(X509ContentType.Pfx);

        try
        {
            Certificate = X509CertificateLoader.LoadPkcs12(pfx, null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }

        Fingerprint = Pin(Certificate);
    }

    public static string Pin(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    public void Save(FleetState state)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        var data = JsonSerializer.SerializeToUtf8Bytes(state, AppJsonContext.Default.FleetState);

        try
        {
            var encrypted = ProtectedData.Protect(data, state.MachineId.ToByteArray(), DataProtectionScope.CurrentUser);

            SettingsProfileStore.WriteAtomically(_path, Convert.ToBase64String(encrypted));
            State = state;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public void Dispose()
    {
        Certificate.Dispose();
        CryptographicOperations.ZeroMemory(State.PrivateKey);
    }
}
