using System.Net;
using System.Security.Cryptography.X509Certificates;
using FieldProbe.Core.Security;
using FieldProbe.Drivers.OpcUa;

namespace FieldProbe.Tests;

public class OpcUaTrustListTests : IDisposable
{
    private readonly string _pki = Path.Combine(Path.GetTempPath(), "fp-trust-" + Guid.NewGuid().ToString("N"));
    private readonly OpcUaTrustList _list;

    public OpcUaTrustListTests() => _list = new OpcUaTrustList(_pki);

    public void Dispose()
    {
        if (Directory.Exists(_pki)) Directory.Delete(_pki, recursive: true);
    }

    private static X509Certificate2 Server(string uri = "urn:SRV-PROD01:Kepware", string cn = "KEPServerEX") =>
        CertificateGenerator.Create(new CertificateRequestInfo(CertificatePurpose.OpcUaApplication, cn, ApplicationUri: uri,
            DnsNames: new[] { "SRV-PROD01" }, IpAddresses: new[] { IPAddress.Loopback }, ValidityYears: 1));

    [Fact]
    public void Servidor_novo_e_desconhecido_e_depois_de_confiar_e_aceito()
    {
        using var cert = Server();
        Assert.Equal(ServerCertificateStatus.Unknown, _list.Evaluate(cert).Status);

        _list.Trust(cert);

        var decision = _list.Evaluate(cert);
        Assert.Equal(ServerCertificateStatus.Trusted, decision.Status);
        Assert.True(decision.Accepted);
        Assert.Single(_list.Trusted());
        Assert.Single(Directory.GetFiles(_list.TrustedFolder, "*.der"));
    }

    [Fact]
    public void Certificado_novo_de_servidor_conhecido_e_detectado_como_mudanca()
    {
        using var old = Server();
        using var renewed = Server(); // same application URI, new key
        _list.Trust(old);

        var decision = _list.Evaluate(renewed);

        Assert.Equal(ServerCertificateStatus.Changed, decision.Status);
        Assert.False(decision.Accepted);
        Assert.Equal(old.Thumbprint, decision.Previous!.Thumbprint);
    }

    [Fact]
    public void Outro_servidor_nao_conta_como_mudanca()
    {
        using var a = Server("urn:SRV-A:App");
        using var b = Server("urn:SRV-B:App");
        _list.Trust(a);

        Assert.Equal(ServerCertificateStatus.Unknown, _list.Evaluate(b).Status);
    }

    [Fact]
    public void Recusar_tira_dos_confiaveis_e_bloqueia()
    {
        using var cert = Server();
        _list.Trust(cert);
        _list.Reject(cert);

        Assert.Equal(ServerCertificateStatus.Rejected, _list.Evaluate(cert).Status);
        Assert.Empty(_list.Trusted());
        Assert.Single(_list.Rejected());

        _list.Trust(cert); // "Move to trusted"
        Assert.Equal(ServerCertificateStatus.Trusted, _list.Evaluate(cert).Status);
        Assert.Empty(_list.Rejected());
    }

    [Fact]
    public void Remover_volta_a_ser_desconhecido()
    {
        using var cert = Server();
        _list.Trust(cert);
        _list.Remove(cert);

        Assert.Equal(ServerCertificateStatus.Unknown, _list.Evaluate(cert).Status);
        Assert.Empty(_list.Trusted());
    }

    [Fact]
    public void So_desta_vez_aceita_sem_salvar()
    {
        using var cert = Server("urn:SRV-ONCE:" + Guid.NewGuid().ToString("N"));
        OpcUaTrustList.AllowOnce(cert);

        Assert.Equal(ServerCertificateStatus.AllowedOnce, _list.Evaluate(cert).Status);
        Assert.Empty(_list.Trusted());
    }

    [Fact]
    public void Certificado_confiavel_vencido_e_recusado()
    {
        // A certificate that expired yesterday, made directly (the generator only creates valid ones)
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest("CN=Old Server", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var expired = request.CreateSelfSigned(DateTimeOffset.Now.AddYears(-2), DateTimeOffset.Now.AddDays(-1));
        _list.Trust(expired);

        Assert.Equal(ServerCertificateStatus.Expired, _list.Evaluate(expired).Status);
        Assert.True(OpcUaTrustList.DaysToExpiry(expired) < 0);
    }

    [Fact]
    public void Le_certificados_colocados_a_mao_na_pasta_em_PEM_ou_DER()
    {
        using var der = Server("urn:A:x", "A");
        using var pem = Server("urn:B:x", "B");
        Directory.CreateDirectory(_list.TrustedFolder);
        File.WriteAllBytes(Path.Combine(_list.TrustedFolder, "a.der"), der.Export(X509ContentType.Cert));
        File.WriteAllText(Path.Combine(_list.TrustedFolder, "b.crt"), pem.ExportCertificatePem());
        File.WriteAllText(Path.Combine(_list.TrustedFolder, "lixo.crt"), "not a certificate");

        Assert.Equal(new[] { "A", "B" }, _list.Trusted().Select(OpcUaTrustList.DisplayName));
        Assert.Equal(ServerCertificateStatus.Trusted, _list.Evaluate(pem).Status);
    }

    [Fact]
    public void Informacoes_do_certificado()
    {
        using var cert = Server();
        Assert.Equal("urn:SRV-PROD01:Kepware", OpcUaTrustList.ApplicationUri(cert));
        Assert.Equal("KEPServerEX", OpcUaTrustList.DisplayName(cert));
        Assert.True(OpcUaTrustList.IsSelfSigned(cert));
        Assert.InRange(OpcUaTrustList.DaysToExpiry(cert), 360, 366);
        Assert.Equal("AB:CD:01", OpcUaTrustList.FormatThumbprint("ABCD01"));
    }
}
