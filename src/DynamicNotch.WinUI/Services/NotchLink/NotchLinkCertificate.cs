using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DynamicNotch.Services;

namespace DynamicNotch.NotchLink;

/// <summary>
/// The PC's TLS certificate for Notch Link (docs/protocol.md §12): self-signed ECDSA P-256, made on first use and kept
/// for good in notch-link-cert.bin as a PFX encrypted with DPAPI for the current Windows user. Phones pin its
/// <see cref="Fingerprint"/> (SHA-256 of the DER bytes), so it must never change on its own: losing it means pairing
/// every phone again.
/// </summary>
internal sealed class NotchLinkCertificate : IDisposable
{
    private const string FileName = "notch-link-cert.bin";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DynamicNotch.NotchLinkCert.v1");

    public X509Certificate2 Certificate { get; }
    /// <summary>64 lowercase hex characters.</summary>
    public string Fingerprint { get; }

    private NotchLinkCertificate(X509Certificate2 cert)
    {
        Certificate = cert;
        Fingerprint = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
    }

    public static NotchLinkCertificate LoadOrCreate()
    {
        string path = Path.Combine(SettingsService.DataFolder, FileName);
        if (File.Exists(path))
        {
            try
            {
                var pfx = SecretStore.Dpapi(File.ReadAllBytes(path), Entropy, null, protect: false);
                if (pfx != null)
                {
                    var loaded = Load(pfx);
                    CryptographicOperations.ZeroMemory(pfx);
                    if (loaded.HasPrivateKey) return new NotchLinkCertificate(loaded);
                    loaded.Dispose();
                }
                NotchLinkLog.Warn("The saved Notch Link certificate can't be read on this Windows account; making a new one (phones must pair again)");
            }
            catch (Exception ex) { NotchLinkLog.Error("Reading the Notch Link certificate failed; making a new one (phones must pair again)", ex); }
            try { File.Move(path, path + ".bad", overwrite: true); } catch { }
        }

        var fresh = Create();
        var blob = SecretStore.Dpapi(fresh, Entropy, "Dynamic Notch Link certificate", protect: true)
                   ?? throw new InvalidOperationException("Windows couldn't encrypt the Notch Link certificate.");
        Directory.CreateDirectory(SettingsService.DataFolder);
        File.WriteAllBytes(path, blob);
        var cert = new NotchLinkCertificate(Load(fresh));
        CryptographicOperations.ZeroMemory(fresh);
        NotchLinkLog.Info($"Created the Notch Link TLS certificate, fingerprint {cert.Fingerprint}");
        return cert;
    }

    /// <summary>A new self-signed server certificate, as PFX bytes (no password: the file is DPAPI-encrypted instead).</summary>
    private static byte[] Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN=Dynamic Notch Link ({Environment.MachineName})", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false)); // server auth
        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        return cert.Export(X509ContentType.Pkcs12);
    }

    // UserKeySet, not EphemeralKeySet: Windows' TLS stack (SChannel) can't serve from an ephemeral key. Without
    // PersistKeySet the key container is deleted again when the certificate is disposed.
    private static X509Certificate2 Load(byte[] pfx) => new(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);

    public void Dispose() => Certificate.Dispose();
}
