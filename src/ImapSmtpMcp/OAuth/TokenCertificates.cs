using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ImapSmtpMcp.OAuth;

/// <summary>
/// Loads the token signing and encryption certificates, generating them on first start when none
/// are configured.
/// </summary>
/// <remarks>
/// The certificates only sign and encrypt this server's own tokens; nobody else validates them,
/// so self-signed is exactly right. They are written to the data directory with owner-only
/// permissions where the platform supports it.
/// </remarks>
public static class TokenCertificates {
    public static X509Certificate2 LoadOrCreate(
        string? configuredPath, string? configuredPassword, string dataDirectory, string name,
        X509KeyUsageFlags usage, ILogger? logger = null) {

        if (!string.IsNullOrWhiteSpace(configuredPath)) {
            if (!File.Exists(configuredPath)) {
                throw new FileNotFoundException($"The configured OAuth certificate was not found at '{configuredPath}'.", configuredPath);
            }
            return X509CertificateLoader.LoadPkcs12FromFile(configuredPath, configuredPassword, X509KeyStorageFlags.EphemeralKeySet);
        }

        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, $"{name}.pfx");
        if (File.Exists(path)) {
            return X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.EphemeralKeySet);
        }

        using var key = RSA.Create(3072);
        var request = new CertificateRequest($"CN=ImapSmtpMcp {name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));

        var bytes = certificate.Export(X509ContentType.Pkcs12);
        File.WriteAllBytes(path, bytes);
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        logger?.LogInformation("Generated the OAuth {Name} certificate at {Path}.", name, path);
        return X509CertificateLoader.LoadPkcs12(bytes, password: null, X509KeyStorageFlags.EphemeralKeySet);
    }
}
