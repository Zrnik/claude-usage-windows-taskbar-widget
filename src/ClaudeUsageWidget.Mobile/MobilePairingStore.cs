using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ClaudeUsageWidget.Mobile;

internal sealed record PairedMobileDevice(string Id, string Name, string Mode, DateTimeOffset PairedAt, string TokenHash);

internal sealed class MobilePairingStore(string directory) : IDisposable
{
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectoryMode = PrivateFileMode | UnixFileMode.UserExecute;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private string Pathname => Path.Combine(directory, "pairing.json");
    private SavedPairing? _saved;
    private byte[]? _pendingCertificate;

    public X509Certificate2? Certificate { get; private set; }
    public IReadOnlyList<PairedMobileDevice> Devices => _saved?.Devices ?? [];

    public void Load()
    {
        if (!File.Exists(Pathname))
            return;

        RestrictPermissions();
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Pathname, PrivateFileMode);

        var saved = JsonSerializer.Deserialize<SavedPairing>(File.ReadAllBytes(Pathname), JsonOptions);
        if (saved?.Certificate is null || saved.Devices is null || saved.Devices.Any(device =>
                device?.TokenHash is null || !MobileRequest.IsValidToken(device.TokenHash) ||
                !Guid.TryParseExact(device.Id, "N", out _) || string.IsNullOrWhiteSpace(device.Name) ||
                device.Mode is not ("direct" or "tailscale")))
            throw new InvalidDataException("Invalid stored mobile pairing data.");

        Certificate = OpenCertificate(saved.Certificate);
        _saved = saved;
    }

    public X509Certificate2 EnsureCertificate()
    {
        if (Certificate is not null)
            return Certificate;

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=AI Usage Widget Mobile", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var now = DateTimeOffset.UtcNow;
        using var generated = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        var bytes = generated.Export(X509ContentType.Pkcs12);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                _pendingCertificate = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                Certificate = ImportCertificate(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        else
        {
            Certificate = ImportCertificate(bytes);
            _pendingCertificate = bytes;
        }

        return Certificate;
    }

    public void PersistCertificate()
    {
        if (_pendingCertificate is null)
            return;

        Save(new SavedPairing(_pendingCertificate, []));
        _pendingCertificate = null;
    }

    public void SaveDevices(IReadOnlyList<PairedMobileDevice> devices)
    {
        if (_saved is null)
            throw new InvalidOperationException("Mobile pairing certificate is unavailable.");

        Save(_saved with { Devices = devices });
    }

    private static X509Certificate2 OpenCertificate(byte[] stored)
    {
        if (!OperatingSystem.IsWindows())
            return ImportCertificate(stored);

        var bytes = ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
        try
        {
            return ImportCertificate(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static X509Certificate2 ImportCertificate(byte[] bytes)
    {
        // Schannel needs a user key container. Omitting PersistKeySet lets .NET delete the
        // imported key when the certificate is disposed. The DPAPI-protected PFX survives restarts.
        var flags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
        var certificate = new X509Certificate2(bytes, (string?)null, flags);
        if (certificate.HasPrivateKey)
            return certificate;

        certificate.Dispose();
        throw new InvalidDataException("Stored mobile certificate has no private key.");
    }

    private void Save(SavedPairing saved)
    {
        RestrictPermissions();
        var temporaryFile = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = PrivateFileMode;

            using (var stream = new FileStream(temporaryFile, options))
            {
                JsonSerializer.Serialize(stream, saved, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryFile, Pathname, overwrite: true);
            _saved = saved;
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }

    private void RestrictPermissions()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        Directory.CreateDirectory(directory, PrivateDirectoryMode);
        File.SetUnixFileMode(directory, PrivateDirectoryMode);
    }

    public void Dispose() => Certificate?.Dispose();

    private sealed record SavedPairing(byte[] Certificate, IReadOnlyList<PairedMobileDevice> Devices);
}
