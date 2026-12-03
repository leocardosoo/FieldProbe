using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Parameters;
using Workstation.ServiceModel.Ua;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace FieldProbe.Drivers.OpcUa;

/// <summary>
/// Certificate store of an OPC UA connection: FieldProbe's own certificate comes from the DirectoryStore
/// (pki/own) and the server's certificate is checked against <see cref="OpcUaTrustList"/>.
/// </summary>
internal sealed class TrustingCertificateStore : ICertificateStore
{
    private readonly DirectoryStore _own;
    private readonly OpcUaTrustList _trustList;
    private readonly bool _verify;

    public TrustingCertificateStore(string pkiPath, bool verifyServerCertificate, OpcUaTrustList? trustList = null)
    {
        _own = new DirectoryStore(pkiPath, acceptAllRemoteCertificates: true, createLocalCertificateIfNotExist: true);
        _trustList = trustList ?? new OpcUaTrustList(pkiPath);
        _verify = verifyServerCertificate;
    }

    /// <summary>Last certificate the server presented (also when verification is off).</summary>
    public X509Certificate2? ServerCertificate { get; private set; }

    /// <summary>Why the server's certificate was refused, or null if it was not.</summary>
    public ServerCertificateDecision? Refusal { get; private set; }

    public Task<(BcCertificate? Certificate, RsaKeyParameters? Key)> GetLocalCertificateAsync(
        ApplicationDescription applicationDescription, ILogger? logger, CancellationToken token) =>
        _own.GetLocalCertificateAsync(applicationDescription, logger, token);

    public Task<bool> ValidateRemoteCertificateAsync(BcCertificate certificate, ILogger? logger, CancellationToken token)
    {
        var cert = new X509Certificate2(certificate.GetEncoded());
        ServerCertificate = cert;
        if (!_verify) return Task.FromResult(true);

        var decision = _trustList.Evaluate(cert);
        Refusal = decision.Accepted ? null : decision;
        return Task.FromResult(decision.Accepted);
    }
}

/// <summary>The server presented a certificate that is not trusted (unknown, changed, expired or rejected).</summary>
public sealed class ServerCertificateException : Exception
{
    public ServerCertificateException(ServerCertificateDecision decision, string endpointUrl, string message, Exception? inner = null)
        : base(message, inner)
    {
        Decision = decision;
        EndpointUrl = endpointUrl;
    }

    public ServerCertificateDecision Decision { get; }

    public string EndpointUrl { get; }
}
