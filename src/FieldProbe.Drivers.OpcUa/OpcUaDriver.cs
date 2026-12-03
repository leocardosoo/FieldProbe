using System.Security.Cryptography.X509Certificates;
using FieldProbe.Core;
using FieldProbe.Core.Codec;
using Workstation.ServiceModel.Ua;
using Workstation.ServiceModel.Ua.Channels;
using FpDataType = FieldProbe.Core.DataType;

namespace FieldProbe.Drivers.OpcUa;

/// <summary>
/// OPC UA driver (client) based on Workstation.UaClient (MIT).
/// On-demand browsing, read/write with the native type, native subscriptions and security diagnostics.
/// </summary>
public sealed class OpcUaDriver : DriverBase, IDiagnosticsProvider
{
    public const string Protocol = "OPC UA";

    private const string PolicyPrefix = "http://opcfoundation.org/UA/SecurityPolicy#";

    private ClientSessionChannel? _channel;
    private X509Certificate2? _serverCertificate;

    public override string ProtocolName => Protocol;

    public override bool IsConnected => _channel?.State == CommunicationState.Opened;

    internal ClientSessionChannel? Channel => _channel;

    protected override string Endpoint(ConnectionSettings s) => NormalizeUrl(s);

    // ----- Connection -----

    protected override async Task OpenAsync(ConnectionSettings settings, CancellationToken ct)
    {
        var url = NormalizeUrl(settings);
        var policyName = settings.GetOption("SecurityPolicy", "Auto");

        var description = new ApplicationDescription
        {
            ApplicationName = "FieldProbe",
            ApplicationUri = OpcUaCertificateStore.ApplicationUri,
            ApplicationType = ApplicationType.Client
        };

        // FieldProbe's certificate is created automatically in pki/own on the first secure connection
        // (or generated in Tools > Certificate generator). The server's one is checked against pki/trusted.
        // With policy None there is no encryption or signature: checking the certificate would only get in the way.
        var verify = settings.GetBoolOption("VerifyServerCertificate", true) &&
                     !policyName.Equals("None", StringComparison.OrdinalIgnoreCase);
        var store = new TrustingCertificateStore(OpcUaCertificateStore.DefaultPkiPath, verify);

        var user = settings.GetOption("User", string.Empty);
        IUserIdentity identity = user.Length > 0
            ? new UserNameIdentity(user, settings.GetOption("Password", string.Empty))
            : new AnonymousIdentity();

        var channel = new ClientSessionChannel(description, store, identity, url, PolicyUri(policyName));
        OnTrace(R.F("OpcUa.OpenSecureChannelCreateSessionPoliticaLogin", url, policyName, (user.Length > 0 ? user : R.T("OpcUa.Anonimo"))), FrameDirection.Tx);

        var timeout = TimeSpan.FromMilliseconds(Math.Max(5000, settings.TimeoutMs * 2));
        try
        {
            await channel.OpenAsync().WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await AbortQuietly(channel).ConfigureAwait(false);
            throw new TimeoutException(R.F("OpcUa.OServidorNaoRespondeuEm", timeout.TotalSeconds));
        }
        catch (Exception ex)
        {
            await AbortQuietly(channel).ConfigureAwait(false);
            if (store.Refusal is { } refusal)
            {
                OnTrace(R.F("OpcUa.CertificadoRecusadoTrace", OpcUaTrustList.DisplayName(refusal.Certificate), R.T($"OpcUa.Status.{refusal.Status}")), FrameDirection.Rx);
                throw new ServerCertificateException(refusal, url, ExplainRefusal(refusal), ex);
            }
            throw new InvalidOperationException(ExplainOpenError(ex), ex);
        }

        _channel = channel;
        _serverCertificate = store.ServerCertificate ?? ServerCertificateFromEndpoint(channel.RemoteEndpoint);
        var endpoint = channel.RemoteEndpoint;
        OnTrace(R.F("OpcUa.SessaoAberta", endpoint?.EndpointUrl, ShortPolicy(endpoint?.SecurityPolicyUri), endpoint?.SecurityMode), FrameDirection.Rx);
    }

    protected override async Task CloseAsync()
    {
        var channel = _channel;
        _channel = null;
        if (channel is null) return;

        try
        {
            await channel.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch
        {
            await AbortQuietly(channel).ConfigureAwait(false);
        }
    }

    internal Task EnsureSessionAsync(CancellationToken ct) => EnsureConnectedAsync(ct);

    internal void Trace(string message) => OnTrace(message);

    // ----- Browsing -----

    public override async Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var channel = _channel ?? throw new InvalidOperationException(R.T("OpcUa.NaoConectado"));
        var nodeId = parent?.Key ?? ObjectIds.ObjectsFolder;

        var request = new BrowseRequest
        {
            NodesToBrowse = new[]
            {
                new BrowseDescription
                {
                    NodeId = NodeId.Parse(nodeId),
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = NodeId.Parse(ReferenceTypeIds.HierarchicalReferences),
                    NodeClassMask = (uint)NodeClass.Variable | (uint)NodeClass.Object,
                    IncludeSubtypes = true,
                    ResultMask = (uint)BrowseResultMask.All
                }
            },
            RequestedMaxReferencesPerNode = 2000
        };

        OnTrace($"Browse {nodeId}", FrameDirection.Tx);
        var response = await channel.BrowseAsync(request).ConfigureAwait(false);
        var references = response.Results?.FirstOrDefault()?.References ?? Array.Empty<ReferenceDescription>();
        OnTrace(R.F("OpcUa.BrowseReferencias", nodeId, references.Length), FrameDirection.Rx);

        var nodes = new List<TagNode>();
        foreach (var reference in references)
        {
            if (reference.NodeId is null) continue;
            var id = ExpandedNodeId.ToNodeId(reference.NodeId, channel.NamespaceUris)?.ToString();
            if (string.IsNullOrEmpty(id)) continue;

            var name = reference.DisplayName?.Text;
            if (string.IsNullOrWhiteSpace(name)) name = reference.BrowseName?.Name ?? id;

            nodes.Add(reference.NodeClass == NodeClass.Variable
                ? new TagNode(name, new TagAddress(id, FpDataType.Auto)) { Key = id, Description = id, HasLazyChildren = false }
                : new TagNode(name) { Key = id, Description = id, HasLazyChildren = true });
        }

        return nodes
            .OrderBy(n => n.IsFolder ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // ----- Read / write -----

    protected override async Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct)
    {
        var dataValue = await ReadDataValueAsync(address.Address).ConfigureAwait(false);
        if (StatusCode.IsBad(dataValue.StatusCode))
            throw new InvalidOperationException(R.F("OpcUa.OServidorRetornouPara", dataValue.StatusCode, address.Address));

        return ConvertValue(dataValue.Value, address.DataType);
    }

    protected override async Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct)
    {
        var channel = _channel ?? throw new InvalidOperationException(R.T("OpcUa.NaoConectado"));

        object typed;
        if (address.DataType != FpDataType.Auto)
        {
            typed = ValueCodec.ConvertTo(value, address.DataType);
        }
        else
        {
            // Finds the native type by reading the current value: the server requires the exact type.
            var current = await ReadDataValueAsync(address.Address).ConfigureAwait(false);
            if (current.Value is Array)
                throw new NotSupportedException(R.T("OpcUa.EscritaDeArraysAindaNao"));
            typed = current.Value is null ? value : ValueCodec.ConvertTo(value, current.Value.GetType());
        }

        OnTrace($"Write {address.Address} = {typed} ({typed.GetType().Name})", FrameDirection.Tx);
        var response = await channel.WriteAsync(new WriteRequest
        {
            NodesToWrite = new[]
            {
                new WriteValue
                {
                    NodeId = NodeId.Parse(address.Address),
                    AttributeId = AttributeIds.Value,
                    Value = new DataValue(typed)
                }
            }
        }).ConfigureAwait(false);

        var result = response.Results?.FirstOrDefault() ?? default;
        if (StatusCode.IsBad(result))
            throw new InvalidOperationException(R.F("OpcUa.OServidorRecusouAEscrita", result));
    }

    internal async Task<DataValue> ReadDataValueAsync(string nodeId)
    {
        var channel = _channel ?? throw new InvalidOperationException(R.T("OpcUa.NaoConectado"));
        var response = await channel.ReadAsync(new ReadRequest
        {
            NodesToRead = new[] { new ReadValueId { NodeId = NodeId.Parse(nodeId), AttributeId = AttributeIds.Value } },
            TimestampsToReturn = TimestampsToReturn.Both
        }).ConfigureAwait(false);

        return response.Results?.FirstOrDefault() ?? throw new InvalidDataException(R.T("OpcUa.RespostaDeLeituraVazia"));
    }

    internal static object? ConvertValue(object? value, FpDataType type) =>
        type == FpDataType.Auto || value is null || value is Array ? value : ValueCodec.ConvertTo(value, type);

    public override IDisposable Subscribe(TagAddress address, int intervalMs, Action<TagValue> onValue) =>
        new OpcUaMonitoredItem(this, address, intervalMs, onValue);

    // ----- Diagnostics -----

    public async Task<IReadOnlyList<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var channel = _channel!;
        var endpoint = channel.RemoteEndpoint;

        items.Add(new("Endpoint", endpoint?.EndpointUrl ?? "-"));

        var policy = ShortPolicy(endpoint?.SecurityPolicyUri);
        var mode = endpoint?.SecurityMode.ToString() ?? "-";
        var severity = policy switch
        {
            "None" => DiagnosticSeverity.Critical,
            "Basic128Rsa15" or "Basic256" => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Ok
        };
        items.Add(new(R.T("OpcUa.Seguranca"), R.F("OpcUa.PoliticaModo", policy, mode), severity));
        if (policy == "None")
            items.Add(new(R.T("OpcUa.Seguranca"), R.T("OpcUa.SessaoSemCriptografiaNemAssinatura"), DiagnosticSeverity.Critical));
        if (policy is "Basic128Rsa15" or "Basic256")
            items.Add(new(R.T("OpcUa.Seguranca"), R.F("OpcUa.APoliticaEstaObsoletaDeprecada", policy), DiagnosticSeverity.Warning));

        var tokens = endpoint?.UserIdentityTokens?.Select(t => t.TokenType.ToString()).Distinct().ToList() ?? new List<string>();
        items.Add(new(R.T("OpcUa.Autenticacao"), R.F("OpcUa.TiposDeLoginAceitosNeste", (tokens.Count == 0 ? "-" : string.Join(", ", tokens))),
            tokens.Contains("Anonymous") ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok));
        if (tokens.Contains("Anonymous"))
            items.Add(new(R.T("OpcUa.Autenticacao"), R.T("OpcUa.AcessoAnonimoPermitidoQualquerCliente"), DiagnosticSeverity.Warning));

        try
        {
            var status = await ReadDataValueAsync(VariableIds.Server_ServerStatus).ConfigureAwait(false);
            if (status.Value is ServerStatusDataType serverStatus)
            {
                var build = serverStatus.BuildInfo;
                items.Add(new(R.T("OpcUa.Server"), R.F("OpcUa.ProductVendor", build?.ProductName, build?.ManufacturerName)));
                items.Add(new(R.T("OpcUa.Server"), R.F("OpcUa.VersaoBuild", build?.SoftwareVersion, build?.BuildNumber)));
                items.Add(new(R.T("OpcUa.Server"), R.F("OpcUa.StateTime", serverStatus.State, serverStatus.CurrentTime.ToLocalTime()),
                    serverStatus.State == ServerState.Running ? DiagnosticSeverity.Ok : DiagnosticSeverity.Warning));

                var drift = (DateTime.UtcNow - serverStatus.CurrentTime.ToUniversalTime()).TotalSeconds;
                if (Math.Abs(drift) > 5)
                    items.Add(new(R.T("OpcUa.Server"), R.F("OpcUa.RelogioDoServidorDifereS", drift), DiagnosticSeverity.Warning));
            }
        }
        catch (Exception ex)
        {
            items.Add(new(R.T("OpcUa.Server"), R.F("OpcUa.NaoFoiPossivelLerServerStatus", ErrorText.Of(ex)), DiagnosticSeverity.Warning));
        }

        // ----- Certificates -----
        var certCategory = R.T("OpcUa.Certificados");
        if (_serverCertificate is { } server)
        {
            var status = OpcUaTrustList.Default.Evaluate(server).Status;
            items.Add(new(certCategory, R.F("OpcUa.CertServidor", OpcUaTrustList.DisplayName(server),
                OpcUaTrustList.IsSelfSigned(server) ? R.T("OpcUa.Autoassinado") : server.Issuer)));
            items.Add(new(certCategory, R.F("OpcUa.CertImpressao", OpcUaTrustList.FormatThumbprint(server.Thumbprint))));
            items.Add(ExpiryItem(certCategory, R.T("OpcUa.DoServidor"), server));
            var verify = Settings?.GetBoolOption("VerifyServerCertificate", true) ?? true;
            items.Add(status switch
            {
                ServerCertificateStatus.Trusted => new(certCategory, R.T("OpcUa.CertNaListaDeConfiaveis"), DiagnosticSeverity.Ok),
                ServerCertificateStatus.AllowedOnce => new(certCategory, R.T("OpcUa.CertAceitoSoDestaVez"), DiagnosticSeverity.Warning),
                _ when !verify || policy == "None" => new(certCategory, R.T("OpcUa.CertNaoVerificado"), DiagnosticSeverity.Warning),
                _ => new(certCategory, R.T("OpcUa.CertNaoConfiavel"), DiagnosticSeverity.Warning)
            });
        }
        using (var own = OpcUaCertificateStore.GetCurrent())
        {
            if (own is not null) items.Add(ExpiryItem(certCategory, R.T("OpcUa.DoFieldProbe"), own));
        }

        items.Add(new("Namespaces", string.Join(" | ", channel.NamespaceUris.Select((uri, i) => $"ns={i}: {uri}"))));
        items.Add(new(R.T("OpcUa.Estatisticas"), Statistics.Snapshot().ToString()));
        return items;
    }

    // ----- Utilities -----

    private static string NormalizeUrl(ConnectionSettings settings)
    {
        var url = settings.Host.Trim();
        if (url.StartsWith("opc.tcp://", StringComparison.OrdinalIgnoreCase)) return url;
        var port = settings.Port > 0 ? settings.Port : 4840;
        return url.Contains(':') ? $"opc.tcp://{url}" : $"opc.tcp://{url}:{port}";
    }

    private static string? PolicyUri(string name) =>
        name.Equals("Auto", StringComparison.OrdinalIgnoreCase) || name.Length == 0 ? null : PolicyPrefix + name;

    private static string ShortPolicy(string? uri) =>
        string.IsNullOrEmpty(uri) ? "-" : uri[(uri.LastIndexOf('#') + 1)..];

    private static string ExplainRefusal(ServerCertificateDecision d)
    {
        var name = OpcUaTrustList.DisplayName(d.Certificate);
        return d.Status switch
        {
            ServerCertificateStatus.Changed => R.F("OpcUa.CertificadoMudou", name),
            ServerCertificateStatus.Expired => R.F("OpcUa.CertificadoConfiavelVencido", name, d.Certificate.NotAfter.ToString("d")),
            ServerCertificateStatus.Rejected => R.F("OpcUa.CertificadoNaListaDeRecusados", name),
            _ => R.F("OpcUa.CertificadoDesconhecido", name)
        };
    }

    private static X509Certificate2? ServerCertificateFromEndpoint(EndpointDescription? endpoint)
    {
        try
        {
            return endpoint?.ServerCertificate is { Length: > 0 } raw ? new X509Certificate2(raw) : null;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Validity of a certificate as a diagnostic line: expired = critical, expiring soon = warning.</summary>
    private static DiagnosticItem ExpiryItem(string category, string who, X509Certificate2 cert)
    {
        var days = OpcUaTrustList.DaysToExpiry(cert);
        var until = cert.NotAfter.ToString("d");
        if (!OpcUaTrustList.IsValidNow(cert))
            return new(category, days < 0 ? R.F("OpcUa.CertVencido", who, until) : R.F("OpcUa.CertAindaNaoValido", who, cert.NotBefore.ToString("d")), DiagnosticSeverity.Critical);
        if (days <= OpcUaTrustList.ExpiryWarningDays)
            return new(category, R.F("OpcUa.CertVenceEm", who, days, until), DiagnosticSeverity.Warning);
        return new(category, R.F("OpcUa.CertValidoAte", who, until), DiagnosticSeverity.Ok);
    }

    private static string ExplainOpenError(Exception ex)
    {
        var message = ErrorText.OfBase(ex);
        if (message.Contains("same certificate", StringComparison.OrdinalIgnoreCase))
            return R.T("OpcUa.OServidorDevolveuUmCertificado") +
                   R.T("OpcUa.ComumEmServidoresPythonAsyncua") +
                   R.F("OpcUa.Detail", message);
        if (message.Contains("BadIdentityToken", StringComparison.OrdinalIgnoreCase) || message.Contains("BadUserAccessDenied", StringComparison.OrdinalIgnoreCase))
            return R.F("OpcUa.LoginRecusadoPeloServidorConfira", message);
        if (message.Contains("BadSecurityChecksFailed", StringComparison.OrdinalIgnoreCase) || message.Contains("BadCertificate", StringComparison.OrdinalIgnoreCase))
            return R.F("OpcUa.FalhaDeSegurancaCertificadoO", message);
        if (message.Contains("BadSecurityPolicyRejected", StringComparison.OrdinalIgnoreCase) || message.Contains("No endpoint", StringComparison.OrdinalIgnoreCase))
            return R.F("OpcUa.OServidorNaoOfereceA", message);
        return message;
    }

    private static async Task AbortQuietly(ClientSessionChannel channel)
    {
        try
        {
            await channel.AbortAsync().ConfigureAwait(false);
        }
        catch
        {
            // ignora
        }
    }
}

/// <summary>Native monitoring (Subscription + MonitoredItem), recreated automatically after reconnection.</summary>
internal sealed class OpcUaMonitoredItem : IDisposable, IObserver<PublishResponse>
{
    private readonly OpcUaDriver _driver;
    private readonly TagAddress _address;
    private readonly double _intervalMs;
    private readonly Action<TagValue> _onValue;
    private readonly CancellationTokenSource _cts = new();
    private ClientSessionChannel? _channel;
    private IDisposable? _streamToken;
    private uint _subscriptionId;
    private int _generation = -1;
    private bool _receivedAny;

    public OpcUaMonitoredItem(OpcUaDriver driver, TagAddress address, int intervalMs, Action<TagValue> onValue)
    {
        _driver = driver;
        _address = address;
        _intervalMs = Math.Max(50, intervalMs);
        _onValue = onValue;
        var token = _cts.Token;
        _ = Task.Run(() => SupervisorAsync(token));
    }

    private async Task SupervisorAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_generation != _driver.ConnectionGeneration || !_driver.IsConnected || _channel?.State != CommunicationState.Opened)
                {
                    await _driver.EnsureSessionAsync(ct).ConfigureAwait(false);
                    await CreateAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Emit(new TagValue(_address, null, Quality.Bad, DateTime.Now, TimeSpan.Zero, ErrorText.Of(ex)));
            }

            try
            {
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await DeleteAsync().ConfigureAwait(false);
    }

    private async Task CreateAsync()
    {
        await DeleteAsync().ConfigureAwait(false);

        var channel = _driver.Channel ?? throw new InvalidOperationException(R.T("OpcUa.NaoConectado"));
        var generation = _driver.ConnectionGeneration;

        var subscription = await channel.CreateSubscriptionAsync(new CreateSubscriptionRequest
        {
            RequestedPublishingInterval = _intervalMs,
            RequestedMaxKeepAliveCount = 10,
            RequestedLifetimeCount = 30,
            PublishingEnabled = true
        }).ConfigureAwait(false);

        _channel = channel;
        _subscriptionId = subscription.SubscriptionId;
        _streamToken = channel.Subscribe(this);

        var created = await channel.CreateMonitoredItemsAsync(new CreateMonitoredItemsRequest
        {
            SubscriptionId = _subscriptionId,
            TimestampsToReturn = TimestampsToReturn.Both,
            ItemsToCreate = new[]
            {
                new MonitoredItemCreateRequest
                {
                    ItemToMonitor = new ReadValueId { NodeId = NodeId.Parse(_address.Address), AttributeId = AttributeIds.Value },
                    MonitoringMode = MonitoringMode.Reporting,
                    RequestedParameters = new MonitoringParameters
                    {
                        ClientHandle = 1,
                        SamplingInterval = _intervalMs,
                        QueueSize = 1,
                        DiscardOldest = true
                    }
                }
            }
        }).ConfigureAwait(false);

        var status = created.Results?.FirstOrDefault()?.StatusCode ?? default;
        if (StatusCode.IsBad(status))
            throw new InvalidOperationException(R.F("OpcUa.OServidorRecusouOMonitoramento", _address.Address, status));

        _generation = generation;
        _driver.Trace(R.F("OpcUa.SubscriptionCriadaParaAmostragemMs", _subscriptionId, _address.Address, _intervalMs));

        if (!_receivedAny)
            Emit(new TagValue(_address, null, Quality.Uncertain, DateTime.Now, TimeSpan.Zero, R.T("OpcUa.AguardandoAPrimeiraNotificacao")));
    }

    private async Task DeleteAsync()
    {
        _streamToken?.Dispose();
        _streamToken = null;

        var channel = _channel;
        var id = _subscriptionId;
        _channel = null;
        _subscriptionId = 0;

        if (channel is { State: CommunicationState.Opened } && id != 0)
        {
            try
            {
                await channel.DeleteSubscriptionsAsync(new DeleteSubscriptionsRequest { SubscriptionIds = new[] { id } }).ConfigureAwait(false);
            }
            catch
            {
                // ignore: the session may already be closed
            }
        }
    }

    public void OnNext(PublishResponse response)
    {
        if (response.SubscriptionId != _subscriptionId || _subscriptionId == 0) return;
        var data = response.NotificationMessage?.NotificationData;
        if (data is null) return;

        foreach (var change in data.OfType<DataChangeNotification>())
        {
            foreach (var item in change.MonitoredItems ?? Array.Empty<MonitoredItemNotification>())
            {
                var dataValue = item.Value;
                if (dataValue is null) continue;

                _receivedAny = true;
                var bad = StatusCode.IsBad(dataValue.StatusCode);
                var timestamp = dataValue.SourceTimestamp == default ? DateTime.Now : dataValue.SourceTimestamp.ToLocalTime();
                object? value = null;
                string? error = bad ? $"Status {dataValue.StatusCode}" : null;

                if (!bad)
                {
                    try
                    {
                        value = OpcUaDriver.ConvertValue(dataValue.Value, _address.DataType);
                    }
                    catch (Exception ex)
                    {
                        bad = true;
                        error = R.F("OpcUa.ConversaoParaFalhou", _address.DataType, ErrorText.Of(ex));
                    }
                }

                Emit(new TagValue(_address, value, bad ? Quality.Bad : Quality.Good, timestamp, TimeSpan.Zero, error, dataValue.Value?.GetType().Name));
            }
        }
    }

    public void OnError(Exception error)
    {
    }

    public void OnCompleted()
    {
    }

    private void Emit(TagValue value)
    {
        try
        {
            _onValue(value);
        }
        catch
        {
            // a consumer error does not bring the subscription down
        }
    }

    public void Dispose() => _cts.Cancel();
}

public static class OpcUaDrivers
{
    public static DriverInfo Info => new()
    {
        Protocol = OpcUaDriver.Protocol,
        Category = "OPC",
        Description = R.T("OpcUa.ClienteOPCUAOpcTcp"),
        Factory = () => new OpcUaDriver(),
        HostLabel = "Endpoint URL",
        DefaultHost = "opc.tcp://127.0.0.1:4840",
        UsesPort = false,
        AddressHelp = R.T("OpcUa.NodeIdNs2SCanal"),
        AddressExample = "ns=2;s=Temperatura",
        DefaultDataType = FpDataType.Auto,
        Options = new[]
        {
            new DriverOption("SecurityPolicy", R.T("OpcUa.PoliticaDeSeguranca"), OptionKind.Choice, "Auto",
                new[] { "Auto", "None", "Basic256Sha256", "Aes128_Sha256_RsaOaep", "Aes256_Sha256_RsaPss", "Basic256", "Basic128Rsa15" },
                R.T("OpcUa.AutoEscolheOEndpointMais")),
            new DriverOption("User", R.T("OpcUa.Usuario"), OptionKind.Text, string.Empty, Help: R.T("OpcUa.VazioLoginAnonimo")),
            new DriverOption("Password", R.T("OpcUa.Password"), OptionKind.Password, string.Empty),
            new DriverOption("VerifyServerCertificate", R.T("OpcUa.VerificarCertificado"), OptionKind.Bool, "true", Help: R.T("OpcUa.VerificarCertificadoAjuda")),
            new DriverOption("AutoReconnect", R.T("OpcUa.ReconexaoAutomatica"), OptionKind.Bool, "true")
        }
    };
}
