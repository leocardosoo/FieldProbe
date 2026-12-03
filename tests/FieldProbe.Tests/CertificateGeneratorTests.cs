using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FieldProbe.Core.Security;
using FieldProbe.Drivers.OpcUa;
using Workstation.ServiceModel.Ua;

namespace FieldProbe.Tests;

public class CertificateGeneratorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fp-cert-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static X509Certificate2 OpcUa(string? organization = "Teste", string uri = "urn:TESTHOST:FieldProbe") => CertificateGenerator.Create(new CertificateRequestInfo(
        CertificatePurpose.OpcUaApplication, "FieldProbe", organization, uri,
        new[] { "TESTHOST" }, new[] { IPAddress.Parse("192.168.0.10") }, ValidityYears: 2));

    [Fact]
    public void Certificado_OPC_UA_tem_URI_usos_e_validade()
    {
        using var cert = OpcUa();

        Assert.True(cert.HasPrivateKey);
        Assert.Equal(cert.Subject, cert.Issuer); // self-signed
        Assert.Contains("CN=FieldProbe", cert.Subject);
        Assert.Contains("DC=TESTHOST", cert.Subject);
        Assert.Equal(2048, cert.GetRSAPublicKey()!.KeySize);
        Assert.Equal("sha256RSA", cert.SignatureAlgorithm.FriendlyName);
        Assert.InRange((cert.NotAfter - cert.NotBefore).TotalDays, 365 * 2 - 1, 366 * 2 + 1);

        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        Assert.Contains("TESTHOST", san.EnumerateDnsNames());
        Assert.Contains(IPAddress.Parse("192.168.0.10"), san.EnumerateIPAddresses());
        Assert.Contains("urn:TESTHOST:FieldProbe", san.Format(false));

        var usage = cert.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages;
        Assert.True(usage.HasFlag(X509KeyUsageFlags.DataEncipherment));
        Assert.True(usage.HasFlag(X509KeyUsageFlags.KeyCertSign));
        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value).ToList();
        Assert.Contains("1.3.6.1.5.5.7.3.1", eku);
        Assert.Contains("1.3.6.1.5.5.7.3.2", eku);
    }

    [Fact]
    public void Certificado_de_assinatura_de_codigo_so_tem_codeSigning()
    {
        using var cert = CertificateGenerator.Create(new CertificateRequestInfo(CertificatePurpose.CodeSigning, "FieldProbe Dev", KeySize: 3072));

        Assert.Equal(3072, cert.GetRSAPublicKey()!.KeySize);
        Assert.Empty(cert.Extensions.OfType<X509SubjectAlternativeNameExtension>());
        var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value);
        Assert.Equal(new[] { "1.3.6.1.5.5.7.3.3" }, eku);
    }

    [Fact]
    public void Exporta_pfx_der_crt_e_key_sem_sobrescrever()
    {
        using var cert = CertificateGenerator.Create(new CertificateRequestInfo(CertificatePurpose.TlsServer, "broker.local",
            DnsNames: new[] { "broker.local" }));

        var first = CertificateGenerator.Export(cert, _dir, "broker.local tls", "s3nha");
        var second = CertificateGenerator.Export(cert, _dir, "broker.local tls", null);

        Assert.EndsWith("broker.local-tls.pfx", first.Pfx);
        Assert.EndsWith("broker.local-tls-2.pfx", second.Pfx);

        using var fromPfx = new X509Certificate2(first.Pfx, "s3nha");
        Assert.True(fromPfx.HasPrivateKey);
        Assert.Equal(cert.Thumbprint, fromPfx.Thumbprint);
        Assert.Equal(cert.Thumbprint, new X509Certificate2(first.Der).Thumbprint);
        Assert.Equal(cert.Thumbprint, X509Certificate2.CreateFromPem(File.ReadAllText(first.CertificatePem)).Thumbprint);

        Assert.Contains("ENCRYPTED PRIVATE KEY", File.ReadAllText(first.PrivateKeyPem));
        Assert.Contains("BEGIN PRIVATE KEY", File.ReadAllText(second.PrivateKeyPem));
        using var rsa = RSA.Create();
        rsa.ImportFromEncryptedPem(File.ReadAllText(first.PrivateKeyPem), "s3nha");
        Assert.Equal(cert.GetRSAPublicKey()!.ExportRSAPublicKey(), rsa.ExportRSAPublicKey());
    }

    [Theory]
    [InlineData("Linha 1: CLP", "Linha-1--CLP")]
    [InlineData("  ", "certificate")]
    public void Nome_de_arquivo_seguro(string text, string expected) =>
        Assert.Equal(expected, CertificateGenerator.SafeFileName(text));

    [Fact]
    public async Task Certificado_instalado_e_usado_pela_pilha_OPC_UA()
    {
        const string uri = "urn:TESTHOST:FieldProbe";
        using var old = OpcUa(null);
        using var cert = OpcUa(null);
        Assert.Null(OpcUaCertificateStore.Install(old, _dir, uri));
        var backup = OpcUaCertificateStore.Install(cert, _dir, uri);

        Assert.NotNull(backup);
        Assert.Single(Directory.GetFiles(Path.Combine(backup!, "certs")));
        Assert.Equal(cert.Thumbprint, OpcUaCertificateStore.GetCurrent(_dir)!.Thumbprint);

        // The same store FieldProbe's OPC UA driver opens: must find our certificate and key (and not create a new one)
        var store = new DirectoryStore(_dir, acceptAllRemoteCertificates: true, createLocalCertificateIfNotExist: false);
        var app = new ApplicationDescription { ApplicationName = "FieldProbe", ApplicationUri = uri, ApplicationType = ApplicationType.Client };
        var (found, key) = await store.GetLocalCertificateAsync(app);

        Assert.NotNull(found);
        Assert.NotNull(key);
        Assert.Equal(new System.Numerics.BigInteger(cert.GetSerialNumber(), isUnsigned: true).ToString(), found!.SerialNumber.ToString());
    }

    [Fact]
    public void Instalacao_recusa_certificado_que_a_pilha_OPC_UA_ignoraria()
    {
        using var withOrg = OpcUa("Teste");
        using var otherHost = OpcUa(null, "urn:OUTRO:FieldProbe");

        Assert.Contains("subject", OpcUaCertificateStore.CheckUsable(withOrg, "urn:TESTHOST:FieldProbe"));
        Assert.Contains("URI", OpcUaCertificateStore.CheckUsable(otherHost, "urn:TESTHOST:FieldProbe"));
        Assert.Null(OpcUaCertificateStore.CheckUsable(OpcUa(null), "urn:TESTHOST:FieldProbe"));
        Assert.Throws<InvalidOperationException>(() => OpcUaCertificateStore.Install(withOrg, _dir, "urn:TESTHOST:FieldProbe"));
        Assert.False(Directory.Exists(_dir));
    }
}
