using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FieldProbe.Drivers.OpcUa;

/// <summary>
/// FieldProbe's own OPC UA application certificate, kept in the folder used by Workstation.UaClient's DirectoryStore:
/// <c>pki/own/certs/SERIAL.crt</c> (DER) and <c>pki/own/private/SERIAL.key</c> (PEM, PKCS#1).
/// </summary>
public static class OpcUaCertificateStore
{
    /// <summary>%LOCALAPPDATA%\FieldProbe\pki</summary>
    public static string DefaultPkiPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldProbe", "pki");

    /// <summary>Application URI FieldProbe presents to OPC UA servers; must be in the certificate's SAN.</summary>
    public static string ApplicationUri => $"urn:{Dns.GetHostName()}:FieldProbe";

    /// <summary>Certificate FieldProbe currently uses (public part only), or null if none was created yet.</summary>
    public static X509Certificate2? GetCurrent(string? pkiPath = null)
    {
        var dir = Path.Combine(pkiPath ?? DefaultPkiPath, "own", "certs");
        if (!Directory.Exists(dir)) return null;
        X509Certificate2? best = null;
        foreach (var file in Directory.EnumerateFiles(dir, "*.crt"))
        {
            try
            {
                var cert = new X509Certificate2(file);
                if (best is null || cert.NotBefore > best.NotBefore)
                {
                    best?.Dispose();
                    best = cert;
                }
                else cert.Dispose();
            }
            catch (CryptographicException)
            {
                // unreadable file: ignored, like the OPC UA stack does
            }
        }
        return best;
    }

    /// <summary>
    /// The OPC UA stack only picks up a certificate whose subject is exactly <c>CN=FieldProbe, DC=HOST</c>
    /// and whose SAN has the URI <c>urn:HOST:FieldProbe</c>. Returns why it would be ignored, or null if it is usable.
    /// </summary>
    public static string? CheckUsable(X509Certificate2 certificate, string applicationUri)
    {
        if (!certificate.HasPrivateKey || certificate.GetRSAPublicKey() is null)
            return "The certificate has no RSA private key.";

        // urn:HOST:FieldProbe -> CN=FieldProbe, DC=HOST
        var parts = applicationUri.StartsWith("urn:", StringComparison.OrdinalIgnoreCase) ? applicationUri[4..].Split(':', 2) : Array.Empty<string>();
        if (parts.Length != 2) return $"Unexpected application URI '{applicationUri}'.";
        var expected = new X500DistinguishedName($"CN={parts[1]}, DC={parts[0]}");
        var subject = certificate.SubjectName;
        static string[] Rdns(X500DistinguishedName n) => n.Decode(X500DistinguishedNameFlags.UseNewLines)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.ToUpperInvariant()).OrderBy(r => r, StringComparer.Ordinal).ToArray();
        if (!Rdns(subject).SequenceEqual(Rdns(expected)))
            return $"The subject must be exactly '{expected.Name}' (it is '{subject.Name}').";

        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var uris = san is null ? Array.Empty<string>() : SanUris(san);
        if (!uris.Contains(applicationUri, StringComparer.Ordinal))
            return $"The subject alternative name must contain the URI '{applicationUri}'.";
        return null;
    }

    private static string[] SanUris(X509SubjectAlternativeNameExtension san)
    {
        var reader = new System.Formats.Asn1.AsnReader(san.RawData, System.Formats.Asn1.AsnEncodingRules.DER).ReadSequence();
        var uris = new List<string>();
        var uriTag = new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 6);
        while (reader.HasData)
        {
            var tag = reader.PeekTag();
            if (tag.HasSameClassAndValue(uriTag)) uris.Add(reader.ReadCharacterString(System.Formats.Asn1.UniversalTagNumber.IA5String, uriTag));
            else reader.ReadEncodedValue();
        }
        return uris.ToArray();
    }

    /// <summary>
    /// Makes <paramref name="certificate"/> (with private key) the one FieldProbe uses on secure connections.
    /// The previous files are moved to <c>pki/own/backup-yyyyMMdd-HHmmss</c>. Returns the backup folder, or null if there was nothing to keep.
    /// </summary>
    public static string? Install(X509Certificate2 certificate, string? pkiPath = null, string? applicationUri = null)
    {
        var problem = CheckUsable(certificate, applicationUri ?? ApplicationUri);
        if (problem is not null) throw new InvalidOperationException(problem);
        using var rsa = FieldProbe.Core.Security.CertificateGenerator.ExportableRsa(certificate);
        var own = Path.Combine(pkiPath ?? DefaultPkiPath, "own");
        var certs = Path.Combine(own, "certs");
        var keys = Path.Combine(own, "private");

        string? backup = null;
        foreach (var dir in new[] { certs, keys })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                backup ??= Path.Combine(own, $"backup-{DateTime.Now:yyyyMMdd-HHmmss}");
                var target = Path.Combine(backup, Path.GetFileName(dir));
                Directory.CreateDirectory(target);
                File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            }
        }

        Directory.CreateDirectory(certs);
        Directory.CreateDirectory(keys);
        // Same file name the stack uses when it creates the certificate itself: serial number in decimal
        var name = new BigInteger(certificate.GetSerialNumber(), isUnsigned: true, isBigEndian: false).ToString();
        File.WriteAllBytes(Path.Combine(certs, name + ".crt"), certificate.Export(X509ContentType.Cert));
        File.WriteAllText(Path.Combine(keys, name + ".key"), rsa.ExportRSAPrivateKeyPem() + "\n", Encoding.ASCII);
        return backup;
    }
}
