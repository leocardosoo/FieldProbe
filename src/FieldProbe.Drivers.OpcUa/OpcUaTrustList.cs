using System.Collections.Concurrent;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FieldProbe.Drivers.OpcUa;

/// <summary>Result of checking a server certificate against the trust list.</summary>
public enum ServerCertificateStatus
{
    /// <summary>In the trusted list and within its validity.</summary>
    Trusted,

    /// <summary>Accepted "only this time" in this run of the app.</summary>
    AllowedOnce,

    /// <summary>Never seen: the user must decide.</summary>
    Unknown,

    /// <summary>The server (same application URI or subject) had another certificate in the trusted list: it changed.</summary>
    Changed,

    /// <summary>In the trusted list, but expired or not yet valid.</summary>
    Expired,

    /// <summary>The user put it in the rejected list.</summary>
    Rejected
}

public sealed record ServerCertificateDecision(ServerCertificateStatus Status, X509Certificate2 Certificate, X509Certificate2? Previous = null)
{
    public bool Accepted => Status is ServerCertificateStatus.Trusted or ServerCertificateStatus.AllowedOnce;
}

/// <summary>
/// Trusted and rejected OPC UA server certificates (<c>pki/trusted</c> and <c>pki/rejected</c>, DER files),
/// the same layout used by Workstation.UaClient and most OPC UA tools.
/// </summary>
public sealed class OpcUaTrustList
{
    /// <summary>Days before expiry from which FieldProbe warns.</summary>
    public const int ExpiryWarningDays = 30;

    // "Only this time": thumbprints accepted until the app is closed (shared by all connections)
    private static readonly ConcurrentDictionary<string, byte> AllowedThisRun = new(StringComparer.OrdinalIgnoreCase);

    public OpcUaTrustList(string? pkiPath = null)
    {
        PkiPath = pkiPath ?? OpcUaCertificateStore.DefaultPkiPath;
    }

    public static OpcUaTrustList Default { get; } = new();

    public string PkiPath { get; }

    public string TrustedFolder => Path.Combine(PkiPath, "trusted");

    public string RejectedFolder => Path.Combine(PkiPath, "rejected");

    public IReadOnlyList<X509Certificate2> Trusted() => Load(TrustedFolder);

    public IReadOnlyList<X509Certificate2> Rejected() => Load(RejectedFolder);

    public ServerCertificateDecision Evaluate(X509Certificate2 certificate)
    {
        // "Only this time" wins over everything: it was a conscious decision of the user in this run
        if (AllowedThisRun.ContainsKey(certificate.Thumbprint))
            return new(ServerCertificateStatus.AllowedOnce, certificate);

        if (Find(RejectedFolder, certificate.Thumbprint) is not null)
            return new(ServerCertificateStatus.Rejected, certificate);

        if (Find(TrustedFolder, certificate.Thumbprint) is not null)
            return IsValidNow(certificate)
                ? new(ServerCertificateStatus.Trusted, certificate)
                : new(ServerCertificateStatus.Expired, certificate);

        // Same server (application URI, or subject when there is no URI) with another trusted certificate?
        var uri = ApplicationUri(certificate);
        var previous = Trusted().FirstOrDefault(t => uri is not null
            ? string.Equals(ApplicationUri(t), uri, StringComparison.Ordinal)
            : string.Equals(t.Subject, certificate.Subject, StringComparison.Ordinal));
        return previous is not null
            ? new(ServerCertificateStatus.Changed, certificate, previous)
            : new(ServerCertificateStatus.Unknown, certificate);
    }

    /// <summary>Puts the certificate in the trusted list (and takes it out of the rejected one).</summary>
    public void Trust(X509Certificate2 certificate)
    {
        Delete(RejectedFolder, certificate.Thumbprint);
        Save(TrustedFolder, certificate);
    }

    /// <summary>Puts the certificate in the rejected list (and takes it out of the trusted one).</summary>
    public void Reject(X509Certificate2 certificate)
    {
        Delete(TrustedFolder, certificate.Thumbprint);
        AllowedThisRun.TryRemove(certificate.Thumbprint, out _);
        Save(RejectedFolder, certificate);
    }

    /// <summary>Forgets the certificate: next time the server is treated as unknown.</summary>
    public void Remove(X509Certificate2 certificate)
    {
        Delete(TrustedFolder, certificate.Thumbprint);
        Delete(RejectedFolder, certificate.Thumbprint);
        AllowedThisRun.TryRemove(certificate.Thumbprint, out _);
    }

    /// <summary>Accepts the certificate until the app is closed, without saving it.</summary>
    public static void AllowOnce(X509Certificate2 certificate) => AllowedThisRun[certificate.Thumbprint] = 0;

    // ----- Certificate helpers -----

    public static bool IsValidNow(X509Certificate2 certificate) =>
        DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter;

    /// <summary>Whole days until expiry (negative if already expired).</summary>
    public static int DaysToExpiry(X509Certificate2 certificate) => (int)Math.Floor((certificate.NotAfter - DateTime.Now).TotalDays);

    public static bool IsSelfSigned(X509Certificate2 certificate) => certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    /// <summary>Thumbprint formatted in pairs (AA:BB:...), as servers usually show it.</summary>
    public static string FormatThumbprint(string thumbprint) =>
        string.Join(":", Enumerable.Range(0, thumbprint.Length / 2).Select(i => thumbprint.Substring(i * 2, 2)));

    /// <summary>Friendly name: CN, or the full subject if there is no CN.</summary>
    public static string DisplayName(X509Certificate2 certificate)
    {
        var cn = certificate.GetNameInfo(X509NameType.SimpleName, false);
        return string.IsNullOrWhiteSpace(cn) ? certificate.Subject : cn;
    }

    /// <summary>First URI in the subject alternative name (the OPC UA application URI), or null.</summary>
    public static string? ApplicationUri(X509Certificate2 certificate) => SanUris(certificate).FirstOrDefault();

    internal static IReadOnlyList<string> SanUris(X509Certificate2 certificate)
    {
        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san is null) return Array.Empty<string>();
        var uris = new List<string>();
        try
        {
            var reader = new AsnReader(san.RawData, AsnEncodingRules.DER).ReadSequence();
            var uriTag = new Asn1Tag(TagClass.ContextSpecific, 6);
            while (reader.HasData)
            {
                if (reader.PeekTag().HasSameClassAndValue(uriTag))
                    uris.Add(reader.ReadCharacterString(UniversalTagNumber.IA5String, uriTag));
                else
                    reader.ReadEncodedValue();
            }
        }
        catch (AsnContentException)
        {
            // malformed extension: no URI
        }
        return uris;
    }

    // ----- Files -----

    private static IReadOnlyList<X509Certificate2> Load(string folder)
    {
        var list = new List<X509Certificate2>();
        if (!Directory.Exists(folder)) return list;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var cert = TryRead(file);
            if (cert is not null && list.All(c => c.Thumbprint != cert.Thumbprint)) list.Add(cert);
        }
        return list.OrderBy(DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static X509Certificate2? TryRead(string file)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is not (".der" or ".crt" or ".cer" or ".pem")) return null;
        try
        {
            return new X509Certificate2(file);
        }
        catch (CryptographicException)
        {
            return null; // not a certificate (CRL, broken file...)
        }
    }

    private static string? Find(string folder, string thumbprint)
    {
        if (!Directory.Exists(folder)) return null;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            using var cert = TryRead(file);
            if (cert is not null && string.Equals(cert.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase)) return file;
        }
        return null;
    }

    private static void Delete(string folder, string thumbprint)
    {
        while (Find(folder, thumbprint) is { } file) File.Delete(file);
    }

    private static void Save(string folder, X509Certificate2 certificate)
    {
        if (Find(folder, certificate.Thumbprint) is not null) return;
        Directory.CreateDirectory(folder);
        var name = Core.Security.CertificateGenerator.SafeFileName(DisplayName(certificate));
        File.WriteAllBytes(Path.Combine(folder, $"{name} [{certificate.Thumbprint}].der"), certificate.Export(X509ContentType.Cert));
    }
}
