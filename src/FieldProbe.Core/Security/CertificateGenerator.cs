using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FieldProbe.Core.Security;

/// <summary>What the certificate will be used for: defines key usage, extended key usage and SANs.</summary>
public enum CertificatePurpose
{
    /// <summary>OPC UA application instance certificate (client or server): URI in the SAN, serverAuth + clientAuth.</summary>
    OpcUaApplication,

    /// <summary>TLS server (MQTT broker, HTTPS, OPC UA over HTTPS...): serverAuth.</summary>
    TlsServer,

    /// <summary>TLS client (mutual TLS on MQTT brokers, for example): clientAuth.</summary>
    TlsClient,

    /// <summary>Signing executables and scripts (signtool, Set-AuthenticodeSignature): codeSigning.</summary>
    CodeSigning
}

/// <summary>Data for a self-signed certificate.</summary>
/// <param name="ApplicationUri">OPC UA only: goes into the SAN as a URI (e.g. urn:HOST:FieldProbe).</param>
/// <param name="DnsNames">Host names that go into the SAN (TLS/OPC UA).</param>
/// <param name="IpAddresses">IP addresses that go into the SAN (TLS/OPC UA).</param>
public sealed record CertificateRequestInfo(
    CertificatePurpose Purpose,
    string CommonName,
    string? Organization = null,
    string? ApplicationUri = null,
    IReadOnlyList<string>? DnsNames = null,
    IReadOnlyList<IPAddress>? IpAddresses = null,
    int ValidityYears = 5,
    int KeySize = 2048);

/// <summary>Files written by <see cref="CertificateGenerator.Export"/>.</summary>
public sealed record CertificateFiles(string Pfx, string Der, string CertificatePem, string PrivateKeyPem);

/// <summary>
/// Creates self-signed RSA/SHA-256 certificates (OPC UA, TLS, code signing) and exports them
/// in the formats servers usually ask for: .pfx (certificate + key), .der, .crt and .key (PEM).
/// </summary>
public static class CertificateGenerator
{
    public static readonly int[] KeySizes = { 2048, 3072, 4096 };

    private const string OidServerAuth = "1.3.6.1.5.5.7.3.1";
    private const string OidClientAuth = "1.3.6.1.5.5.7.3.2";
    private const string OidCodeSigning = "1.3.6.1.5.5.7.3.3";

    /// <summary>Creates the certificate with its private key (exportable).</summary>
    public static X509Certificate2 Create(CertificateRequestInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.CommonName))
            throw new ArgumentException("Common name is required.", nameof(info));
        if (!KeySizes.Contains(info.KeySize))
            throw new ArgumentOutOfRangeException(nameof(info), info.KeySize, "Key size must be 2048, 3072 or 4096.");
        if (info.ValidityYears is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(info), info.ValidityYears, "Validity must be between 1 and 30 years.");
        if (info.Purpose == CertificatePurpose.OpcUaApplication && string.IsNullOrWhiteSpace(info.ApplicationUri))
            throw new ArgumentException("OPC UA certificates need an application URI.", nameof(info));

        using var rsa = RSA.Create(info.KeySize);
        var request = new CertificateRequest(BuildSubject(info), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));

        var keyUsage = info.Purpose switch
        {
            CertificatePurpose.CodeSigning => X509KeyUsageFlags.DigitalSignature,
            // OPC UA Part 6: self-signed application certificates also carry keyCertSign
            CertificatePurpose.OpcUaApplication => X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation |
                                                   X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment |
                                                   X509KeyUsageFlags.KeyCertSign,
            _ => X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment
        };
        request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, true));

        var eku = new OidCollection();
        foreach (var oid in info.Purpose switch
                 {
                     CertificatePurpose.OpcUaApplication => new[] { OidServerAuth, OidClientAuth },
                     CertificatePurpose.TlsServer => new[] { OidServerAuth },
                     CertificatePurpose.TlsClient => new[] { OidClientAuth },
                     _ => new[] { OidCodeSigning }
                 })
            eku.Add(new Oid(oid));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));

        var ski = new X509SubjectKeyIdentifierExtension(request.PublicKey, false);
        request.CertificateExtensions.Add(ski);
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(ski));

        if (info.Purpose != CertificatePurpose.CodeSigning)
        {
            var san = new SubjectAlternativeNameBuilder();
            var any = false;
            if (info.Purpose == CertificatePurpose.OpcUaApplication)
            {
                san.AddUri(new Uri(info.ApplicationUri!.Trim()));
                any = true;
            }
            foreach (var dns in (info.DnsNames ?? Array.Empty<string>()).Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                san.AddDnsName(dns);
                any = true;
            }
            foreach (var ip in (info.IpAddresses ?? Array.Empty<IPAddress>()).Distinct())
            {
                san.AddIpAddress(ip);
                any = true;
            }
            if (any) request.CertificateExtensions.Add(san.Build());
        }

        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F; // positive serial number (DER INTEGER)
        if (serial[0] == 0) serial[0] = 0x01;

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1); // tolerates clocks slightly behind
        var notAfter = notBefore.AddYears(info.ValidityYears);
        using var signed = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(rsa, RSASignaturePadding.Pkcs1),
            notBefore, notAfter, serial);
        using var withKey = signed.CopyWithPrivateKey(rsa);

        // Round trip through PKCS#12 so the key is not tied to the disposed RSA object
        var pfx = withKey.Export(X509ContentType.Pfx);
        return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }

    private static X500DistinguishedName BuildSubject(CertificateRequestInfo info)
    {
        var builder = new X500DistinguishedNameBuilder();
        // OPC UA convention: DC = host name of the application
        if (info.Purpose == CertificatePurpose.OpcUaApplication && info.DnsNames is { Count: > 0 } && !string.IsNullOrWhiteSpace(info.DnsNames[0]))
            builder.AddDomainComponent(info.DnsNames[0].Trim());
        if (!string.IsNullOrWhiteSpace(info.Organization))
            builder.AddOrganizationName(info.Organization.Trim());
        builder.AddCommonName(info.CommonName.Trim());
        return builder.Build();
    }

    /// <summary>
    /// Writes <c>name.pfx</c>, <c>name.der</c>, <c>name.crt</c> (PEM) and <c>name.key</c> (PEM, PKCS#8).
    /// With a password, the .pfx and the .key are encrypted with it. Never overwrites: adds -2, -3... to the name.
    /// </summary>
    public static CertificateFiles Export(X509Certificate2 certificate, string folder, string baseName, string? password)
    {
        Directory.CreateDirectory(folder);
        var name = SafeFileName(baseName);
        var stem = Path.Combine(folder, name);
        for (var n = 2; Exists(stem); n++)
            stem = Path.Combine(folder, $"{name}-{n}");

        using var rsa = ExportableRsa(certificate);
        var hasPassword = !string.IsNullOrEmpty(password);

        var files = new CertificateFiles(stem + ".pfx", stem + ".der", stem + ".crt", stem + ".key");
        File.WriteAllBytes(files.Pfx, certificate.Export(X509ContentType.Pfx, hasPassword ? password : null));
        File.WriteAllBytes(files.Der, certificate.Export(X509ContentType.Cert));
        File.WriteAllText(files.CertificatePem, certificate.ExportCertificatePem() + "\n", Encoding.ASCII);
        var keyPem = hasPassword
            ? rsa.ExportEncryptedPkcs8PrivateKeyPem(password.AsSpan(),
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 100_000))
            : rsa.ExportPkcs8PrivateKeyPem();
        File.WriteAllText(files.PrivateKeyPem, keyPem + "\n", Encoding.ASCII);
        return files;

        static bool Exists(string s) => new[] { ".pfx", ".der", ".crt", ".key" }.Any(ext => File.Exists(s + ext));
    }

    /// <summary>
    /// Copy of the private key that can be exported in plain text (PEM). On Windows, keys loaded from a .pfx
    /// only allow encrypted export, so the key makes a round trip through an encrypted PKCS#8.
    /// </summary>
    public static RSA ExportableRsa(X509Certificate2 certificate)
    {
        using var key = certificate.GetRSAPrivateKey() ?? throw new InvalidOperationException("The certificate has no private key.");
        var temp = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1);
        var copy = RSA.Create();
        copy.ImportEncryptedPkcs8PrivateKey(temp, key.ExportEncryptedPkcs8PrivateKey(temp, pbe), out _);
        return copy;
    }

    /// <summary>Installs the certificate (with its key) in the current user's personal store (certmgr.msc › Personal).</summary>
    public static void InstallInCurrentUserStore(X509Certificate2 certificate)
    {
        var pfx = certificate.Export(X509ContentType.Pfx);
        using var persisted = new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(persisted);
    }

    /// <summary>Removes characters that Windows does not accept in file names.</summary>
    public static string SafeFileName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(text.Trim().Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray()).Trim('-', '.');
        return clean.Length == 0 ? "certificate" : clean;
    }

    /// <summary>Splits "a, b; c" into a list (hostnames and IPs typed by the user).</summary>
    public static IReadOnlyList<string> SplitList(string? text) =>
        (text ?? string.Empty).Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
