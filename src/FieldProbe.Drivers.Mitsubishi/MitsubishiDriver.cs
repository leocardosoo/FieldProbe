using System.Text;
using FieldProbe.Core;
using FieldProbe.Core.Codec;

namespace FieldProbe.Drivers.Mitsubishi;

/// <summary>
/// Driver Mitsubishi MELSEC por MC Protocol (SLMP), frame 3E binário: Q/L, iQ-R e iQ-F (FX5).
/// Na CPU é preciso abrir uma porta "MC Protocol" (iQ-F: "SLMP"), TCP, código Binário.
/// </summary>
public sealed class MitsubishiDriver : DriverBase, IDiagnosticsProvider, IFrameDecoder
{
    public const string Protocol = "Mitsubishi MC (SLMP)";

    /// <summary>SD203: estado de operação da CPU (bits 0 a 3: 0 = RUN, 2 = STOP, 3 = PAUSE).</summary>
    private const int StatusRegister = 203;

    private McClient? _client;
    private McSeries _series = McSeries.QL;
    private bool _healthUnsupported;

    public override string ProtocolName => Protocol;

    public override bool IsConnected => _client?.IsConnected == true;

    protected override string Endpoint(ConnectionSettings s) => $"{s.Host}:{s.Port} ({s.GetOption("Series", MitsubishiDrivers.SeriesQ)})";

    public static McSeries ParseSeries(string text) => text switch
    {
        MitsubishiDrivers.SeriesIqR => McSeries.IqR,
        MitsubishiDrivers.SeriesIqF => McSeries.IqF,
        _ => McSeries.QL
    };

    protected override async Task OpenAsync(ConnectionSettings settings, CancellationToken ct)
    {
        _series = ParseSeries(settings.GetOption("Series", MitsubishiDrivers.SeriesQ));
        _healthUnsupported = false;
        var client = new McClient(settings.Host, settings.Port > 0 ? settings.Port : MitsubishiDrivers.DefaultPort, settings.TimeoutMs,
            (byte)Math.Clamp(settings.GetIntOption("Network", 0), 0, 255),
            (byte)Math.Clamp(settings.GetIntOption("PcNo", 255), 0, 255),
            _series);
        client.Frame += (direction, data, description) => OnFrame(direction, data, description);

        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            // O TCP abrir não garante que é MC Protocol: um pedido curto confirma (lê SD203)
            await client.ReadWordsAsync(Device("SD"), StatusRegister, 1, ct).ConfigureAwait(false);
        }
        catch (McException)
        {
            // A CPU respondeu em MC Protocol (só recusou o SD203): a conexão vale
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

    private static McDevice Device(string symbol) => McAddress.Devices.First(d => d.Symbol == symbol);

    private McAddress ParseAddress(string text) => McAddress.Parse(text, _series);

    // ===================== Árvore =====================

    public override Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default)
    {
        if (parent is not null)
            return Task.FromResult<IReadOnlyList<TagNode>>(parent.Children);

        var series = ParseSeries(Settings?.GetOption("Series", MitsubishiDrivers.SeriesQ) ?? MitsubishiDrivers.SeriesQ);
        var octal = series == McSeries.IqF;
        var custom = CustomTags.Load(Settings);

        TagNode Folder(string name, string key, string hint, string description)
        {
            var folder = new TagNode(name)
            {
                CustomFolder = key,
                AddressHint = hint,
                Description = description + R.T("Mc.OCLPNaoInformaOs")
            };
            CustomTags.AddTo(folder, custom);
            return folder;
        }

        IReadOnlyList<TagNode> roots = new[]
        {
            Folder(R.T("Mc.RegistradoresDeDadosD"), "D", "D0", R.T("Mc.PalavrasDe16BitsD0")),
            Folder(R.T("Mc.RelesInternosM"), "M", "M0", R.T("Mc.BitsInternosDoProgramaM0")),
            Folder(R.T("Mc.EntradasX"), "X", "X0", octal
                ? R.T("Mc.EntradasFisicasNoIQF")
                : R.T("Mc.EntradasFisicasNumeracaoHexadecimalX0")),
            Folder(R.T("Mc.SaidasY"), "Y", "Y0", octal
                ? R.T("Mc.SaidasFisicasNoIQF")
                : R.T("Mc.SaidasFisicasNumeracaoHexadecimalY0")),
            Folder(R.T("Mc.RegistradoresDeLinkW"), "W", "W0", R.T("Mc.PalavrasDeLinkCCLink")),
            Folder(R.T("Mc.RelesDeLinkB"), "B", "B0", R.T("Mc.BitsDeLinkNumeracaoHexadecimal")),
            Folder(R.T("Mc.RegistradoresDeArquivoR"), "R", "R0", R.T("Mc.PalavrasDe16BitsNa")),
            Folder(R.T("Mc.TemporizadoresT"), "T", "TN0", R.T("Mc.TNValorAtualPalavraTS")),
            Folder(R.T("Mc.ContadoresC"), "C", "CN0", R.T("Mc.CNValorAtualPalavraCS")),
            Folder(R.T("Mc.RelesEspeciaisSM"), "SM", "SM400", R.T("Mc.BitsDoSistemaExSM400")),
            Folder(R.T("Mc.RegistradoresEspeciaisSD"), "SD", "SD203", R.T("Mc.PalavrasDoSistemaExSD203"))
        };
        return Task.FromResult(roots);
    }

    public DecodedFrame? DecodeFrame(byte[] data, FrameDirection direction) =>
        data.Length >= 9 && data[1] == 0x00 && (data[0] == 0x50 || data[0] == 0xD0)
            ? McFrameDecoder.Decode(data, _series)
            : null;

    // ===================== Leitura e escrita =====================

    private static int WordCount(DataType type, int length) => type switch
    {
        DataType.Int32 or DataType.UInt32 or DataType.Float32 => 2,
        DataType.Int64 or DataType.Float64 => 4,
        DataType.String => (Math.Clamp(length, 1, 1920) + 1) / 2,
        _ => 1
    };

    /// <summary>Tipo padrão: bit para dispositivos de bit, Int16 (com sinal, padrão Mitsubishi) para palavras.</summary>
    private static DataType Resolve(McAddress a, DataType requested) =>
        requested != DataType.Auto ? requested : a.Device.IsBit || a.IsWordBit ? DataType.Bool : DataType.Int16;

    protected override async Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException(R.T("Mc.NaoConectado"));
        var a = ParseAddress(address.Address);
        var type = Resolve(a, address.DataType);

        if (a.IsWordBit)
        {
            var word = await client.ReadWordsAsync(a.Device, a.Number, 1, ct).ConfigureAwait(false);
            return ((word[0] | (word[1] << 8)) & (1 << a.Bit)) != 0;
        }

        if (a.Device.IsBit && type == DataType.Bool)
            return (await client.ReadBitsAsync(a.Device, a.Number, 1, ct).ConfigureAwait(false))[0];

        var bytes = await client.ReadWordsAsync(a.Device, a.Number, WordCount(type, address.Length), ct).ConfigureAwait(false);
        return Decode(bytes, type, address.Length);
    }

    protected override async Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct)
    {
        var client = _client ?? throw new InvalidOperationException(R.T("Mc.NaoConectado"));
        var a = ParseAddress(address.Address);
        var type = Resolve(a, address.DataType);

        if (a.IsWordBit)
        {
            // Bit de palavra: lê a palavra, muda só o bit e escreve de volta
            var word = await client.ReadWordsAsync(a.Device, a.Number, 1, ct).ConfigureAwait(false);
            var current = (ushort)(word[0] | (word[1] << 8));
            var updated = ValueCodec.ParseBool(value) ? (ushort)(current | (1 << a.Bit)) : (ushort)(current & ~(1 << a.Bit));
            await client.WriteWordsAsync(a.Device, a.Number, new[] { (byte)updated, (byte)(updated >> 8) }, ct).ConfigureAwait(false);
            return;
        }

        if (a.Device.IsBit && type == DataType.Bool)
        {
            await client.WriteBitsAsync(a.Device, a.Number, new[] { ValueCodec.ParseBool(value) }, ct).ConfigureAwait(false);
            return;
        }

        await client.WriteWordsAsync(a.Device, a.Number, Encode(value, type, address.Length), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Mitsubishi guarda cada palavra em little-endian e valores de 32/64 bits com a palavra baixa primeiro
    /// (D100 = parte baixa, D101 = parte alta): o bloco inteiro é little-endian.
    /// </summary>
    public static object Decode(byte[] bytes, DataType type, int length)
    {
        switch (type)
        {
            case DataType.Bool:
                return bytes[0] != 0 || bytes[1] != 0;
            case DataType.Byte:
                return bytes[0];
            case DataType.String:
                var count = Math.Min(Math.Clamp(length, 1, bytes.Length), bytes.Length);
                return Encoding.ASCII.GetString(bytes, 0, count).TrimEnd('\0', ' ');
            default:
                var size = ValueCodec.ByteSize(type);
                var big = bytes.Take(size).Reverse().ToArray();
                return ValueCodec.DecodeBigEndian(big, type);
        }
    }

    public static byte[] Encode(object value, DataType type, int length)
    {
        switch (type)
        {
            case DataType.Bool:
                return new byte[] { ValueCodec.ParseBool(value) ? (byte)1 : (byte)0, 0 };
            case DataType.Byte:
                return new byte[] { ValueCodec.EncodeBigEndian(value, DataType.Byte)[0], 0 };
            case DataType.String:
                var words = WordCount(DataType.String, length);
                var text = Convert.ToString(value) ?? string.Empty;
                var bytes = new byte[words * 2];
                Encoding.ASCII.GetBytes(text, 0, Math.Min(text.Length, Math.Clamp(length, 1, bytes.Length)), bytes, 0);
                return bytes;
            default:
                var big = ValueCodec.EncodeBigEndian(value, type);
                Array.Reverse(big);
                return big;
        }
    }

    // ===================== Estado da CPU =====================

    protected override bool SupportsHealthCheck => !_healthUnsupported;

    protected override async Task<string?> CheckDeviceHealthAsync(CancellationToken ct)
    {
        var client = _client;
        if (client is null) return null;
        try
        {
            var data = await client.ReadWordsAsync(Device("SD"), StatusRegister, 1, ct).ConfigureAwait(false);
            return (data[0] & 0x0F) switch
            {
                2 => R.T("Mc.CPUEmSTOPOPrograma"),
                3 => R.T("Mc.CPUEmPAUSEProgramaPausado"),
                _ => null
            };
        }
        catch (McException)
        {
            _healthUnsupported = true; // esta CPU não deixa ler o SD203: para de consultar
            return null;
        }
    }

    private static string DescribeState(int state) => state switch
    {
        0 => "RUN",
        1 => "STEP-RUN",
        2 => "STOP",
        3 => "PAUSE",
        _ => R.F("Mc.Desconhecido", state)
    };

    public async Task<IReadOnlyList<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        if (Settings is { } s) items.Add(new(R.T("Mc.Conexao"), Endpoint(s)));

        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var client = _client!;
        items.Add(new(R.T("Mc.Sessao"), R.T("Mc.ConectadoMCProtocolFrame3E"), DiagnosticSeverity.Ok));

        try
        {
            var (model, code) = await client.ReadCpuModelAsync(ct).ConfigureAwait(false);
            items.Add(new("CPU", R.F("Mc.ModeloCodigo0x", model, code), DiagnosticSeverity.Ok));
        }
        catch (McException ex)
        {
            items.Add(new("CPU", R.F("Mc.ACPUNaoInformouO", McException.Describe(ex.EndCode))));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            items.Add(new("CPU", R.F("Mc.ModeloIndisponivel", ErrorText.Of(ex))));
        }

        try
        {
            var data = await client.ReadWordsAsync(Device("SD"), StatusRegister, 1, ct).ConfigureAwait(false);
            var state = data[0] & 0x0F;
            var severity = state switch { 0 => DiagnosticSeverity.Ok, 2 => DiagnosticSeverity.Critical, _ => DiagnosticSeverity.Warning };
            items.Add(new(R.T("Mc.EstadoDaCPU"), R.F("Mc.ModoDeOperacaoSD203", DescribeState(state)), severity));

            var error = await client.ReadWordsAsync(Device("SD"), 0, 1, ct).ConfigureAwait(false);
            var errorCode = error[0] | (error[1] << 8);
            items.Add(errorCode == 0
                ? new DiagnosticItem(R.T("Mc.ErroDaCPU"), R.T("Mc.SD00NenhumErroRegistrado"), DiagnosticSeverity.Ok)
                : new DiagnosticItem(R.T("Mc.ErroDaCPU"), R.F("Mc.SD00xCodigoDoUltimo", errorCode, errorCode), DiagnosticSeverity.Warning));
        }
        catch (McException ex)
        {
            items.Add(new(R.T("Mc.EstadoDaCPU"), R.F("Mc.NaoFoiPossivelLerSD203", McException.Describe(ex.EndCode))));
        }

        items.Add(new(R.T("Mc.Seguranca"),
            R.T("Mc.MCProtocolNaoTemAutenticacao") +
            R.T("Mc.RestrinjaOAcessoPorFirewall"),
            DiagnosticSeverity.Warning));
        items.Add(new(R.T("Mc.Estatisticas"), Statistics.Snapshot().ToString()));
        return items;
    }
}

public static class MitsubishiDrivers
{
    public const string SeriesQ = "Q / L";
    public const string SeriesIqR = "iQ-R";
    public const string SeriesIqF = "iQ-F (FX5)";
    public const int DefaultPort = 5000;

    public static DriverInfo Info => new()
    {
        Protocol = MitsubishiDriver.Protocol,
        Category = "Mitsubishi",
        Description = R.T("Mc.MitsubishiMELSECQLIQ"),
        Factory = () => new MitsubishiDriver(),
        DefaultPort = DefaultPort,
        AddressHelp = R.T("Mc.D100Int16D200TipoFloat32"),
        AddressExample = "D0",
        DefaultDataType = DataType.Auto,
        Options = new[]
        {
            new DriverOption("Series", R.T("Mc.SerieDaCPU"), OptionKind.Choice, SeriesQ, new[] { SeriesQ, SeriesIqR, SeriesIqF },
                R.T("Mc.MudaANumeracaoDeX")),
            new DriverOption("Network", R.T("Mc.NoDaRede"), OptionKind.Number, "0", Help: R.T("Mc.0APropriaCPUSo")),
            new DriverOption("PcNo", "Nº do PC", OptionKind.Number, "255", Help: R.T("Mc.2550xFFACPUConectada")),
            new DriverOption("AutoReconnect", R.T("Mc.ReconexaoAutomatica"), OptionKind.Bool, "true")
        }
    };
}
