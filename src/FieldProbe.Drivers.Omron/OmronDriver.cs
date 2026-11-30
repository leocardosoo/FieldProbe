using FieldProbe.Core;
using FieldProbe.Core.Codec;

namespace FieldProbe.Drivers.Omron;

/// <summary>
/// Driver Omron FINS (TCP ou UDP, porta 9600): CS1, CJ1/CJ2, CP1L-E/CP1H com Ethernet e NJ/NX pela porta FINS.
/// Valores de 32 bits seguem o padrão Omron: palavra baixa no endereço menor (D100 = baixa, D101 = alta).
/// </summary>
public sealed class OmronDriver : DriverBase, IDiagnosticsProvider, IFrameDecoder
{
    public const string Protocol = "Omron FINS";

    private FinsClient? _client;
    private bool _healthUnsupported;

    public override string ProtocolName => Protocol;

    public override bool IsConnected => _client?.IsConnected == true;

    protected override string Endpoint(ConnectionSettings s) =>
        $"{s.Host}:{s.Port} (FINS/{s.GetOption("Transport", OmronDrivers.TransportTcp)}" +
        (_client is { } c ? R.F("Fins.NoCLPNoPC", c.PlcNode, c.PcNode) : ")");

    protected override async Task OpenAsync(ConnectionSettings settings, CancellationToken ct)
    {
        _healthUnsupported = false;
        var udp = settings.GetOption("Transport", OmronDrivers.TransportTcp) == OmronDrivers.TransportUdp;
        var client = new FinsClient(settings.Host, settings.Port > 0 ? settings.Port : OmronDrivers.DefaultPort, settings.TimeoutMs, udp,
            (byte)Math.Clamp(settings.GetIntOption("Network", 0), 0, 127),
            (byte)Math.Clamp(settings.GetIntOption("PlcNode", 0), 0, 254),
            (byte)Math.Clamp(settings.GetIntOption("PcNode", 0), 0, 254));
        client.Frame += (direction, data, description) => OnFrame(direction, data, description);

        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            // No UDP não existe conexão: um pedido curto (estado da CPU) confirma que o CLP responde
            if (udp) await client.ReadStatusAsync(ct).ConfigureAwait(false);
        }
        catch (FinsException)
        {
            // O CLP respondeu em FINS (só recusou o comando de estado): a conexão vale
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
    }

    protected override Task CloseAsync()
    {
        _client?.Dispose();
        _client = null;
        return Task.CompletedTask;
    }

    // ===================== Árvore =====================

    public override Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default)
    {
        if (parent is not null)
            return Task.FromResult<IReadOnlyList<TagNode>>(parent.Children);

        var custom = CustomTags.Load(Settings);

        TagNode Folder(string name, string key, string hint, string description)
        {
            var folder = new TagNode(name)
            {
                CustomFolder = key,
                AddressHint = hint,
                Description = description + R.T("Fins.OCLPNaoInformaOs")
            };
            CustomTags.AddTo(folder, custom);
            return folder;
        }

        IReadOnlyList<TagNode> roots = new[]
        {
            Folder(R.T("Fins.MemoriaDeDadosD"), "D", "D0", R.T("Fins.PalavrasDe16BitsD0")),
            Folder(R.T("Fins.EntradasESaidasCIO"), "CIO", "0.00", R.T("Fins.AreaCIOEntradasSaidasE")),
            Folder(R.T("Fins.AreaDeTrabalhoW"), "W", "W0.00", R.T("Fins.BitsEPalavrasInternosW0")),
            Folder(R.T("Fins.AreaRetentivaH"), "H", "H0", R.T("Fins.BitsEPalavrasQueMantem")),
            Folder(R.T("Fins.AreaAuxiliarA"), "A", "A0", R.T("Fins.InformacoesDoSistemaA0A")),
            Folder(R.T("Fins.TemporizadoresT"), "T", "T0", R.T("Fins.ValorAtualPVDoTemporizador")),
            Folder(R.T("Fins.ContadoresC"), "C", "C0", R.T("Fins.ValorAtualPVDoContador")),
            Folder(R.T("Fins.MemoriaEstendidaE"), "E", "E0_0", R.T("Fins.BancosE0AECEx"))
        };
        return Task.FromResult(roots);
    }

    public DecodedFrame? DecodeFrame(byte[] data, FrameDirection direction) =>
        FinsFrameDecoder.CanDecode(data) ? FinsFrameDecoder.Decode(data) : null;

    // ===================== Leitura e escrita =====================

    private static DataType Resolve(FinsAddress a, DataType requested) =>
        requested != DataType.Auto ? requested : a.IsBit ? DataType.Bool : DataType.Int16;

    private static int WordCount(DataType type, int length) => type switch
    {
        DataType.Int32 or DataType.UInt32 or DataType.Float32 => 2,
        DataType.Int64 or DataType.Float64 => 4,
        DataType.String => (Math.Clamp(length, 1, 1980) + 1) / 2,
        _ => 1
    };

    /// <summary>32/64 bits: palavra baixa primeiro (= ordem CDAB do Modbus); texto: 1º caractere no byte alto.</summary>
    private static ByteOrder OrderFor(DataType type) => type == DataType.String ? ByteOrder.ABCD : ByteOrder.CDAB;

    protected override async Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException(R.T("Fins.NaoConectado"));
        var a = FinsAddress.Parse(address.Address);
        var type = Resolve(a, address.DataType);

        if (a.IsBit)
            return await client.ReadBitAsync(a.Area, a.Word, a.Bit, ct).ConfigureAwait(false);

        var words = await client.ReadWordsAsync(a.Area, a.Word, WordCount(type, address.Length), ct).ConfigureAwait(false);
        return ValueCodec.FromRegisters(words, type, OrderFor(type));
    }

    protected override async Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException(R.T("Fins.NaoConectado"));
        var a = FinsAddress.Parse(address.Address);
        var type = Resolve(a, address.DataType);

        if (a.IsBit)
        {
            await client.WriteBitAsync(a.Area, a.Word, a.Bit, ValueCodec.ParseBool(value), ct).ConfigureAwait(false);
            return;
        }

        var words = ValueCodec.ToRegisters(value, type, OrderFor(type), WordCount(type, address.Length));
        await client.WriteWordsAsync(a.Area, a.Word, words, ct).ConfigureAwait(false);
    }

    // ===================== Estado da CPU =====================

    protected override bool SupportsHealthCheck => !_healthUnsupported;

    protected override async Task<string?> CheckDeviceHealthAsync(CancellationToken ct)
    {
        var client = _client;
        if (client is null) return null;
        try
        {
            var status = await client.ReadStatusAsync(ct).ConfigureAwait(false);
            if (status.FatalFlags != 0) return R.F("Fins.CPUComERROFATAL0x", status.FatalFlags, (status.ErrorMessage.Length > 0 ? ": " + status.ErrorMessage : string.Empty));
            return status.IsStopped ? R.T("Fins.CPUEmPROGRAMOPrograma") : null;
        }
        catch (FinsException)
        {
            _healthUnsupported = true; // CPU não responde ao 06 01: para de consultar
            return null;
        }
    }

    public async Task<IReadOnlyList<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var client = _client!;
        if (Settings is { } s) items.Add(new DiagnosticItem(R.T("Fins.Conexao"), Endpoint(s)));
        items.Add(new DiagnosticItem(R.T("Fins.Sessao"), client.IsUdp
            ? R.F("Fins.FINSUDPNoDoCLP", client.PlcNode, client.PcNode)
            : R.F("Fins.FINSTCPNosAtribuidosPelo", client.PcNode, client.PlcNode), DiagnosticSeverity.Ok));

        try
        {
            var (model, version) = await client.ReadModelAsync(ct).ConfigureAwait(false);
            items.Add(new DiagnosticItem("CPU", R.F("Fins.Model", model, version.Length > 0 ? R.F("Fins.Versao2", version) : string.Empty), DiagnosticSeverity.Ok));
        }
        catch (FinsException ex)
        {
            items.Add(new DiagnosticItem("CPU", R.F("Fins.ACPUNaoInformouO", FinsException.Describe(ex.EndCode))));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            items.Add(new DiagnosticItem("CPU", R.F("Fins.ModeloIndisponivel", ErrorText.Of(ex))));
        }

        try
        {
            var status = await client.ReadStatusAsync(ct).ConfigureAwait(false);
            var severity = status.IsStopped ? DiagnosticSeverity.Critical : status.Mode == 0x02 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok;
            var hint = status.Mode == 0x02 ? R.T("Fins.MONITORRodaOProgramaE") : status.IsStopped ? R.T("Fins.OProgramaNaoEstaRodando") : string.Empty;
            items.Add(new DiagnosticItem(R.T("Fins.EstadoDaCPU"), R.F("Fins.ModoDeOperacao", status.ModeText, hint), severity));
            items.Add(status.FatalFlags != 0
                ? new DiagnosticItem(R.T("Fins.ErrosDaCPU"), R.F("Fins.ERROFATALSinalizadores0x", status.FatalFlags, (status.ErrorMessage.Length > 0 ? ": " + status.ErrorMessage : string.Empty)), DiagnosticSeverity.Critical)
                : status.NonFatalFlags != 0
                    ? new DiagnosticItem(R.T("Fins.ErrosDaCPU"), R.F("Fins.ErroNaoFatalSinalizadores0x", status.NonFatalFlags, (status.ErrorMessage.Length > 0 ? ": " + status.ErrorMessage : string.Empty)), DiagnosticSeverity.Warning)
                    : new DiagnosticItem(R.T("Fins.ErrosDaCPU"), R.T("Fins.NenhumErroAtivo"), DiagnosticSeverity.Ok));
        }
        catch (FinsException ex)
        {
            items.Add(new DiagnosticItem(R.T("Fins.EstadoDaCPU"), R.F("Fins.NaoFoiPossivelLerO", FinsException.Describe(ex.EndCode))));
        }

        items.Add(new DiagnosticItem(R.T("Fins.Seguranca"),
            R.T("Fins.FINSNaoTemAutenticacaoNem") +
            R.T("Fins.RestrinjaPorFirewallVLANE"),
            DiagnosticSeverity.Warning));
        items.Add(new DiagnosticItem(R.T("Fins.Estatisticas"), Statistics.Snapshot().ToString()));
        return items;
    }
}

public static class OmronDrivers
{
    public const string TransportTcp = "TCP";
    public const string TransportUdp = "UDP";
    public const int DefaultPort = 9600;

    public static DriverInfo Info => new()
    {
        Protocol = OmronDriver.Protocol,
        Category = "Omron",
        Description = R.T("Fins.OmronFINSPorTCPOu"),
        Factory = () => new OmronDriver(),
        DefaultPort = DefaultPort,
        AddressHelp = R.T("Fins.D100INTD200TipoFloat32"),
        AddressExample = "D0",
        DefaultDataType = DataType.Auto,
        Options = new[]
        {
            new DriverOption("Transport", R.T("Fins.Transporte"), OptionKind.Choice, TransportTcp, new[] { TransportTcp, TransportUdp },
                R.T("Fins.TCPEOPadraoEm")),
            new DriverOption("PlcNode", R.T("Fins.NoDoCLP"), OptionKind.Number, "0", Help: R.T("Fins.SoNoUDP0Ultimo")),
            new DriverOption("PcNode", R.T("Fins.NoDoPC"), OptionKind.Number, "0", Help: R.T("Fins.0AutomaticoTCPOCLP")),
            new DriverOption("Network", R.T("Fins.NoDaRede"), OptionKind.Number, "0", Help: R.T("Fins.0RedeLocalOutroValor")),
            new DriverOption("AutoReconnect", R.T("Fins.ReconexaoAutomatica"), OptionKind.Bool, "true")
        }
    };
}
