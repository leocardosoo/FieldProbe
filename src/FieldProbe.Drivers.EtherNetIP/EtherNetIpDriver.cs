using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FieldProbe.Core;
using FieldProbe.Core.Codec;
using libplctag;
using FpDataType = FieldProbe.Core.DataType;

namespace FieldProbe.Drivers.EtherNetIP;

/// <summary>
/// Driver EtherNet/IP (CIP) via libplctag: ControlLogix/CompactLogix, Micro800, MicroLogix, SLC 500, PLC-5 e Omron NJ/NX.
/// Navega os tags do controlador (ControlLogix/CompactLogix) e identifica o device com ListIdentity.
/// </summary>
public sealed class EtherNetIpDriver : DriverBase, IDiagnosticsProvider, IFrameDecoder
{
    /// <summary>Explica os bytes de um pacote do log (encapsulamento EtherNet/IP · CPF · CIP).</summary>
    public DecodedFrame? DecodeFrame(byte[] data, FrameDirection direction) =>
        data.Length >= 24 ? EipFrameDecoder.Decode(data, direction) : null;

    public const string Protocol = "EtherNet/IP (Allen-Bradley)";

    private readonly Dictionary<string, Tag> _tags = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _tagLock = new(1, 1);
    private bool _connected;
    private EipIdentity? _identity;

    /// <summary>Tags com erro permanente (não existe, índice, Path): próxima tentativa só depois do prazo.</summary>
    private readonly Dictionary<string, (DateTime Until, string Message)> _failedTags = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tipo real (código CIP) de cada tag lido em "Auto": REAL e DINT têm o mesmo tamanho, só o tipo os distingue.</summary>
    private readonly Dictionary<string, FpDataType> _autoTypes = new(StringComparer.OrdinalIgnoreCase);

    public override string ProtocolName => Protocol;

    public override bool IsConnected => _connected;

    private PlcType CurrentPlcType => (Settings?.GetOption("PlcType", "ControlLogix") ?? "ControlLogix") switch
    {
        "Micro800" => PlcType.Micro800,
        "MicroLogix" => PlcType.MicroLogix,
        "SLC 500" => PlcType.Slc500,
        "PLC-5" => PlcType.Plc5,
        "Omron NJ/NX" => PlcType.Omron,
        _ => PlcType.ControlLogix
    };

    private string Gateway => Settings is null ? string.Empty
        : Settings.Port is > 0 and not 44818 ? $"{Settings.Host}:{Settings.Port}" : Settings.Host;

    protected override async Task OpenAsync(ConnectionSettings settings, CancellationToken ct)
    {
        // libplctag conecta sob demanda; validamos o device com ListIdentity (também testa a porta 44818).
        try
        {
            _identity = await ListIdentity.QueryAsync(settings.Host, settings.Port > 0 ? settings.Port : 44818, settings.TimeoutMs,
                (direction, data, description) => OnFrame(direction, data, description), ct).ConfigureAwait(false);
            OnTrace($"Device: {_identity.ProductName} · {_identity.VendorName} · rev {_identity.RevisionMajor}.{_identity.RevisionMinor}", FrameDirection.Rx);
        }
        catch (Exception ex) when (ex is TimeoutException or System.Net.Sockets.SocketException or IOException)
        {
            throw new IOException(R.F("Eip.ODeviceNaoRespondeuAo", settings.Host, ErrorText.Of(ex)), ex);
        }
        catch (Exception ex)
        {
            // Alguns devices não respondem ListIdentity por TCP: seguimos e deixamos a leitura de tags validar.
            OnTrace(R.F("Eip.ListIdentityIndisponivelSeguindoSemIdentificacao", ErrorText.Of(ex)));
        }
        _connected = true;
    }

    protected override async Task CloseAsync()
    {
        _connected = false;
        lock (_failedTags) _failedTags.Clear();
        lock (_lastProbe) _lastProbe.Clear();
        lock (_autoTypes) _autoTypes.Clear();
        await _tagLock.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var tag in _tags.Values) tag.Dispose();
            _tags.Clear();
        }
        finally
        {
            _tagLock.Release();
        }
    }

    private async Task<Tag> GetTagAsync(string name, FpDataType type, CancellationToken ct)
    {
        var key = $"{name}|{type}";
        lock (_failedTags)
        {
            if (_failedTags.TryGetValue(name, out var failed))
            {
                if (DateTime.UtcNow < failed.Until) throw new TagFailedException(failed.Message);
                _failedTags.Remove(name);
            }
        }

        await _tagLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tags.TryGetValue(key, out var existing)) return existing;

            var tag = new Tag
            {
                Name = name,
                Gateway = Gateway,
                PlcType = CurrentPlcType,
                Protocol = libplctag.Protocol.ab_eip,
                Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, Settings?.TimeoutMs ?? 3000))
            };

            var path = Settings?.GetOption("Path", "1,0") ?? "1,0";
            if (CurrentPlcType is PlcType.ControlLogix or PlcType.Omron || (path.Length > 0 && CurrentPlcType is not PlcType.Micro800))
                tag.Path = path;

            // PLCs PCCC (SLC/MicroLogix/PLC-5) exigem o tamanho do elemento.
            if (CurrentPlcType is PlcType.Slc500 or PlcType.MicroLogix or PlcType.Plc5)
                tag.ElementSize = type switch
                {
                    FpDataType.Float32 or FpDataType.Int32 or FpDataType.UInt32 => 4,
                    FpDataType.String => 84,
                    _ => 2
                };

            OnTrace(R.F("Eip.CriandoTagGatewayPath", name, Gateway, tag.Path ?? "-", CurrentPlcType), FrameDirection.Tx);
            try
            {
                await tag.InitializeAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                tag.Dispose();
                throw;
            }

            _tags[key] = tag;
            return tag;
        }
        finally
        {
            _tagLock.Release();
        }
    }

    // ----- Leitura / escrita -----

    protected override async Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct)
    {
        Tag tag;
        try
        {
            tag = await GetTagAsync(address.Address, address.DataType, ct).ConfigureAwait(false);
            await tag.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw await FailAsync(ex, address.Address, ct).ConfigureAwait(false);
        }
        var type = address.DataType == FpDataType.Auto
            ? await ResolveAutoTypeAsync(address.Address, tag.GetSize(), ct).ConfigureAwait(false)
            : address.DataType;
        return Decode(tag, type);
    }

    protected override async Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct)
    {
        Tag tag;
        try
        {
            tag = await GetTagAsync(address.Address, address.DataType, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw await FailAsync(ex, address.Address, ct).ConfigureAwait(false);
        }

        var size = tag.GetSize();
        var type = address.DataType;
        if (type == FpDataType.Auto)
        {
            type = await ResolveAutoTypeAsync(address.Address, size, ct).ConfigureAwait(false);
            if (type == FpDataType.Auto) type = InferType(size, value);
        }
        var inv = CultureInfo.InvariantCulture;
        var normalized = ValueCodec.Normalize(value);

        switch (type)
        {
            case FpDataType.Bool:
                if (size == 1) tag.SetUInt8(0, ValueCodec.ParseBool(value) ? (byte)1 : (byte)0);
                else tag.SetBit(0, ValueCodec.ParseBool(value));
                break;
            case FpDataType.Byte: tag.SetUInt8(0, Convert.ToByte(normalized, inv)); break;
            case FpDataType.Int16: tag.SetInt16(0, Convert.ToInt16(normalized, inv)); break;
            case FpDataType.UInt16: tag.SetUInt16(0, Convert.ToUInt16(normalized, inv)); break;
            case FpDataType.Int32: tag.SetInt32(0, Convert.ToInt32(normalized, inv)); break;
            case FpDataType.UInt32: tag.SetUInt32(0, Convert.ToUInt32(normalized, inv)); break;
            case FpDataType.Int64: tag.SetInt64(0, Convert.ToInt64(normalized, inv)); break;
            case FpDataType.Float32: tag.SetFloat32(0, Convert.ToSingle(normalized, inv)); break;
            case FpDataType.Float64: tag.SetFloat64(0, Convert.ToDouble(normalized, inv)); break;
            case FpDataType.String: tag.SetString(0, Convert.ToString(value, inv) ?? string.Empty); break;
            default: throw new NotSupportedException(R.F("Eip.EscritaDeNaoSuportada", type));
        }

        try
        {
            await tag.WriteAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw await FailAsync(ex, address.Address, ct).ConfigureAwait(false);
        }
    }

    private static object? Decode(Tag tag, FpDataType type)
    {
        var size = tag.GetSize();
        return type switch
        {
            FpDataType.Bool => size == 1 ? tag.GetUInt8(0) != 0 : tag.GetBit(0),
            FpDataType.Byte => tag.GetUInt8(0),
            FpDataType.Int16 => tag.GetInt16(0),
            FpDataType.UInt16 => tag.GetUInt16(0),
            FpDataType.Int32 => tag.GetInt32(0),
            FpDataType.UInt32 => tag.GetUInt32(0),
            FpDataType.Int64 => tag.GetInt64(0),
            FpDataType.Float32 => tag.GetFloat32(0),
            FpDataType.Float64 => tag.GetFloat64(0),
            FpDataType.String => tag.GetString(0),
            _ => size switch
            {
                1 => tag.GetInt8(0),            // BOOL / SINT
                2 => tag.GetInt16(0),           // INT
                4 => tag.GetInt32(0),           // DINT (REAL é resolvido antes pelo tipo CIP)
                8 => tag.GetInt64(0),           // LINT
                88 => tag.GetString(0),         // STRING Logix
                _ => "0x" + Convert.ToHexString(ReadRaw(tag, Math.Min(size, 64))) + (size > 64 ? "…" : string.Empty)
            }
        };
    }

    /// <summary>
    /// Descobre o tipo de um tag lido como "Auto". Só os tamanhos ambíguos (4 bytes: DINT/REAL/UDINT/DWORD;
    /// 8 bytes: LINT/LREAL) precisam disso. Nos PLCs PCCC o tipo vem da letra do arquivo (F8:1 = REAL);
    /// nos Logix, uma leitura CIP direta devolve o código do tipo. O resultado fica em cache até desconectar.
    /// </summary>
    private async Task<FpDataType> ResolveAutoTypeAsync(string name, int size, CancellationToken ct)
    {
        if (size is not (4 or 8)) return FpDataType.Auto;

        if (CurrentPlcType is PlcType.Slc500 or PlcType.MicroLogix or PlcType.Plc5)
            return name.TrimStart().StartsWith("F", StringComparison.OrdinalIgnoreCase) ? FpDataType.Float32 : FpDataType.Auto;

        lock (_autoTypes)
            if (_autoTypes.TryGetValue(name, out var cached)) return cached;

        var type = FpDataType.Auto;
        var s = Settings;
        if (s is not null)
        {
            try
            {
                var path = CurrentPlcType == PlcType.Micro800 ? string.Empty : s.GetOption("Path", "1,0");
                var result = await CipClient.ReadTagAsync(s.Host, s.Port > 0 ? s.Port : 44818, path, name,
                    Math.Min(Math.Max(1000, s.TimeoutMs), 3000),
                    (direction, data, description) => OnFrame(direction, data, description), ct).ConfigureAwait(false);
                if (result.Status.IsSuccess && result.DataType is { } code)
                {
                    type = FromCipType(code);
                    OnTrace(R.F("Eip.TipoDetectado", name, CipErrors.TypeName(code)), FrameDirection.Rx);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                OnTrace(R.F("Eip.DiagnosticoCIPIndisponivel", ErrorText.Of(ex)));
            }
        }

        // guarda também o "não descobri", para não abrir uma conexão extra a cada ciclo
        lock (_autoTypes) _autoTypes[name] = type;
        return type;
    }

    /// <summary>Código de tipo elementar CIP → tipo do FieldProbe (Auto quando não há equivalente direto).</summary>
    public static FpDataType FromCipType(ushort code) => (code & 0x00FF) switch
    {
        0xC1 => FpDataType.Bool,
        0xC3 => FpDataType.Int16,   // INT
        0xC4 => FpDataType.Int32,   // DINT
        0xC5 => FpDataType.Int64,   // LINT
        0xC6 => FpDataType.Byte,    // USINT
        0xC7 => FpDataType.UInt16,  // UINT
        0xC8 => FpDataType.UInt32,  // UDINT
        0xCA => FpDataType.Float32, // REAL
        0xCB => FpDataType.Float64, // LREAL
        0xD3 => FpDataType.UInt32,  // DWORD / BOOL[32]
        _ => FpDataType.Auto        // SINT, estruturas e outros: o Decode decide pelo tamanho
    };

    private static FpDataType InferType(int size, object value) => size switch
    {
        1 => FpDataType.Byte,
        2 => FpDataType.Int16,
        4 => Convert.ToString(value, CultureInfo.InvariantCulture)?.IndexOfAny(new[] { '.', ',' }) >= 0 ? FpDataType.Float32 : FpDataType.Int32,
        8 => FpDataType.Int64,
        88 => FpDataType.String,
        _ => throw new NotSupportedException(R.F("Eip.NaoFoiPossivelDeduzirO", size))
    };

    private static byte[] ReadRaw(Tag tag, int count)
    {
        var bytes = new byte[count];
        for (var i = 0; i < count; i++) bytes[i] = tag.GetUInt8(i);
        return bytes;
    }

    // ----- Navegação (lista de tags do controlador) -----

    public override async Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default)
    {
        if (CurrentPlcType != PlcType.ControlLogix)
        {
            return new[]
            {
                new TagNode(R.F("Eip.NavegacaoDisponivelApenasParaControlLogix", (CurrentPlcType is PlcType.Slc500 or PlcType.MicroLogix or PlcType.Plc5 ? "N7:0, F8:1, B3:0/2" : "MeuTag")))
            };
        }

        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        var program = parent?.Key; // "Program:Nome" para tags de programa
        var listing = program is null ? "@tags" : $"{program}.@tags";

        Tag tag;
        try
        {
            tag = await GetTagAsync(listing, FpDataType.Auto, ct).ConfigureAwait(false);
            await tag.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reason = ErrorText.OfBase(ex);
            return new[]
            {
                new TagNode(reason.Contains("Unsupported", StringComparison.OrdinalIgnoreCase)
                    ? R.T("Eip.EsteControladorNaoPermiteListar")
                    : R.F("Eip.NaoFoiPossivelListarOs", reason))
            };
        }

        var buffer = ReadRaw(tag, tag.GetSize());
        var entries = ParseTagList(buffer);
        OnTrace(R.F("Eip.Simbolos", listing, entries.Count), FrameDirection.Rx);

        var nodes = new List<TagNode>();
        foreach (var entry in entries)
        {
            if (entry.Name.StartsWith("__", StringComparison.Ordinal)) continue;

            if (program is null && entry.Name.StartsWith("Program:", StringComparison.OrdinalIgnoreCase))
            {
                nodes.Add(new TagNode(entry.Name) { Key = entry.Name, HasLazyChildren = true, Description = R.T("Eip.TagsDoPrograma") });
                continue;
            }

            var fullName = program is null ? entry.Name : $"{program}.{entry.Name}";
            var label = $"{entry.Name}  ({entry.TypeName}{(entry.Dimensions > 0 ? $"[{entry.ArraySize}]" : string.Empty)})";

            if (entry.IsStruct)
            {
                nodes.Add(new TagNode(label) { Key = fullName, Description = R.T("Eip.UDTEstruturaMonitoreOsMembros") });
                continue;
            }

            var address = entry.Dimensions > 0 ? $"{fullName}[0]" : fullName;
            nodes.Add(new TagNode(label, new TagAddress(address, entry.DataType)) { Key = address, Description = address });
        }

        return nodes
            .OrderBy(n => n.HasLazyChildren ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private sealed record TagEntry(string Name, ushort SymbolType, int Dimensions, uint ArraySize)
    {
        public bool IsStruct => (SymbolType & 0x8000) != 0;

        public FpDataType DataType => FromCipType(SymbolType);

        public string TypeName => IsStruct ? "UDT" : (SymbolType & 0x00FF) switch
        {
            0xC1 => "BOOL",
            0xC2 => "SINT",
            0xC3 => "INT",
            0xC4 => "DINT",
            0xC5 => "LINT",
            0xC6 => "USINT",
            0xC7 => "UINT",
            0xC8 => "UDINT",
            0xCA => "REAL",
            0xCB => "LREAL",
            0xD3 => "DWORD",
            var t => $"0x{t:X2}"
        };
    }

    /// <summary>Formato do pseudo-tag @tags do libplctag: id(4) tipo(2) tamanho(2) dims(3x4) nomeLen(2) nome.</summary>
    private static List<TagEntry> ParseTagList(byte[] buffer)
    {
        var entries = new List<TagEntry>();
        var pos = 0;
        while (pos + 22 <= buffer.Length)
        {
            var symbolType = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(pos + 4));
            var dim0 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(pos + 8));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(pos + 20));
            pos += 22;
            if (pos + nameLength > buffer.Length) break;
            var name = Encoding.ASCII.GetString(buffer, pos, nameLength);
            pos += nameLength;

            var dimensions = (symbolType >> 13) & 0x03;
            entries.Add(new TagEntry(name, symbolType, dimensions, dim0));
        }
        return entries;
    }

    // ----- Diagnóstico -----

    public async Task<IReadOnlyList<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        var s = Settings ?? throw new InvalidOperationException(R.T("Eip.ConectePrimeiro"));

        try
        {
            var id = await ListIdentity.QueryAsync(s.Host, s.Port > 0 ? s.Port : 44818, s.TimeoutMs,
                (direction, data, description) => OnFrame(direction, data, description), ct).ConfigureAwait(false);
            _identity = id;
            items.Add(new(R.T("Eip.Identificacao"), R.F("Eip.Product", id.ProductName), DiagnosticSeverity.Ok));
            items.Add(new(R.T("Eip.Identificacao"), R.F("Eip.FabricanteTipoCodigo", id.VendorName, id.DeviceTypeName, id.ProductCode)));
            items.Add(new(R.T("Eip.Identificacao"), $"Firmware: {id.RevisionMajor}.{id.RevisionMinor:D3} · Serial: {id.SerialNumber:X8}"));
            items.Add(new(R.T("Eip.Estado"), R.F("Eip.EquipamentoStatus0xEstado", id.StateText, id.StatusText, id.Status, id.State),
                id.StatusSeverity));
        }
        catch (Exception ex)
        {
            items.Add(new(R.T("Eip.Identificacao"), R.F("Eip.ListIdentityFalhou", ErrorText.Of(ex)), DiagnosticSeverity.Warning));
        }

        items.Add(new(R.T("Eip.Configuracao"), R.F("Eip.TipoDeCLPPathGateway", CurrentPlcType, s.GetOption("Path", "1,0"), Gateway)));

        try
        {
            var session = await CipClient.RegisterSessionAsync(s.Host, s.Port > 0 ? s.Port : 44818, s.TimeoutMs,
                (direction, data, description) => OnFrame(direction, data, description), ct).ConfigureAwait(false);
            items.Add(new(R.T("Eip.SessaoCIP"), R.F("Eip.RegisterSessionAceitoSessao0xMensagens", session), DiagnosticSeverity.Ok));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            items.Add(new(R.T("Eip.SessaoCIP"), R.F("Eip.RegisterSessionFalhou", ErrorText.Of(ex)), DiagnosticSeverity.Warning));
        }
        items.Add(new(R.T("Eip.Seguranca"), R.T("Eip.EtherNetIPClassicoNaoAutentica"), DiagnosticSeverity.Warning));
        items.Add(new(R.T("Eip.Estatisticas"), Statistics.Snapshot().ToString()));
        return items;
    }

    /// <summary>
    /// Explica a falha com o código CIP exato: repete a leitura do tag por uma mensagem CIP própria
    /// (Read Tag) e traduz o General/Extended Status devolvido pelo controlador.
    /// Permanent = erro que não se resolve sozinho (tag inexistente, índice, Path...): espaça as novas tentativas.
    /// </summary>
    private async Task<(string Message, bool Permanent)> ExplainAsync(Exception ex, string tagName, CancellationToken ct)
    {
        var basic = Explain(ex, tagName);
        var s = Settings;
        if (s is null || CurrentPlcType is PlcType.Slc500 or PlcType.MicroLogix or PlcType.Plc5)
            return (basic, false); // PLCs PCCC não usam Read Tag simbólico

        lock (_lastProbe)
        {
            // erros passageiros (rede, timeout): no máximo uma consulta CIP extra a cada 15 s por tag
            if (_lastProbe.TryGetValue(tagName, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(15))
                return (basic, false);
            _lastProbe[tagName] = DateTime.UtcNow;
        }

        OnTrace($"libplctag: {ErrorText.OfBase(ex)} ('{tagName}')");
        try
        {
            var path = CurrentPlcType == PlcType.Micro800 ? string.Empty : s.GetOption("Path", "1,0");
            var result = await CipClient.ReadTagAsync(s.Host, s.Port > 0 ? s.Port : 44818, path, tagName,
                Math.Min(Math.Max(1000, s.TimeoutMs), 3000),
                (direction, data, description) => OnFrame(direction, data, description), ct).ConfigureAwait(false);

            if (result.Status.IsSuccess)
                return (R.F("Eip.ALeituraCIPDiretaDe", tagName, CipErrors.TypeName(result.DataType ?? 0)), false);

            var message = CipErrors.Hint(result.Status, tagName);
            OnTrace(message, FrameDirection.Rx);
            return (message, CipErrors.IsPermanent(result.Status));
        }
        catch (Exception probeError) when (probeError is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            OnTrace(R.F("Eip.DiagnosticoCIPIndisponivel", probeError.Message));
            return (basic, false);
        }
    }

    /// <summary>Lança a falha explicada e, se for permanente, guarda para não recriar o tag a cada ciclo.</summary>
    private async Task<Exception> FailAsync(Exception ex, string tagName, CancellationToken ct)
    {
        if (ex is TagFailedException) return new InvalidOperationException(ErrorText.Of(ex));

        var (message, permanent) = await ExplainAsync(ex, tagName, ct).ConfigureAwait(false);
        if (permanent)
            lock (_failedTags) _failedTags[tagName] = (DateTime.UtcNow + RetryPermanentAfter, message);
        return new InvalidOperationException(message, ex);
    }

    private static readonly TimeSpan RetryPermanentAfter = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, DateTime> _lastProbe = new(StringComparer.OrdinalIgnoreCase);

    private sealed class TagFailedException : Exception
    {
        public TagFailedException(string message) : base(message) { }
    }

    protected override bool SupportsHealthCheck => true;

    /// <summary>Consulta o objeto Identity (ListIdentity): falha grave do controlador vira qualidade Bad nas leituras.</summary>
    protected override async Task<string?> CheckDeviceHealthAsync(CancellationToken ct)
    {
        var s = Settings;
        if (s is null) return null;
        var id = await ListIdentity.QueryAsync(s.Host, s.Port > 0 ? s.Port : 44818, s.TimeoutMs, null, ct).ConfigureAwait(false);
        _identity = id;
        return id.State is 4 or 5 || (id.Status & 0x0C00) != 0
            ? R.F("Eip.ControladorEmFalhaGraveO", id.StateText)
            : null;
    }

    private string Explain(Exception ex, string tagName)
    {
        var message = ErrorText.OfBase(ex);
        if (message.Contains("ErrorNotFound", StringComparison.OrdinalIgnoreCase) || message.Contains("NotFound", StringComparison.OrdinalIgnoreCase))
            return R.F("Eip.TagNaoEncontradoTagsDe", tagName, message);
        if (message.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            return R.F("Eip.TimeoutNoTagConfiraO", tagName, message);
        if (message.Contains("BadConnection", StringComparison.OrdinalIgnoreCase) || message.Contains("BadGateway", StringComparison.OrdinalIgnoreCase))
            return R.F("Eip.FalhaDeConexaoCom", Gateway, message);
        return message;
    }
}

public static class EtherNetIpDrivers
{
    public static DriverInfo Info => new()
    {
        Protocol = EtherNetIpDriver.Protocol,
        Category = "Rockwell / CIP",
        Description = R.T("Eip.EtherNetIPCIPParaControlLogix"),
        Factory = () => new EtherNetIpDriver(),
        DefaultPort = 44818,
        AddressHelp = R.T("Eip.NomeDoTagMeuTagProgram"),
        AddressExample = "MeuTag",
        DefaultDataType = FpDataType.Auto,
        Options = new[]
        {
            new DriverOption("PlcType", R.T("Eip.TipoDeCLP"), OptionKind.Choice, "ControlLogix",
                new[] { "ControlLogix", "Micro800", "MicroLogix", "SLC 500", "PLC-5", "Omron NJ/NX" },
                R.T("Eip.ControlLogixTambemValeParaCompactLogix")),
            new DriverOption("Path", R.T("Eip.PathRotaCIP"), OptionKind.Text, "1,0", Help: R.T("Eip.BackplaneSlotDaCPUCompactLogix")),
            new DriverOption("AutoReconnect", R.T("Eip.ReconexaoAutomatica"), OptionKind.Bool, "true")
        }
    };
}
