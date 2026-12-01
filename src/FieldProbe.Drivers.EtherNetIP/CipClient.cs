using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.EtherNetIP;

/// <summary>Status of a CIP reply: General Status (1 byte) + Extended Status (0 or more words).</summary>
public sealed record CipStatus(byte General, IReadOnlyList<ushort> Extended)
{
    public bool IsSuccess => General == 0x00;

    public ushort? FirstExtended => Extended.Count > 0 ? Extended[0] : null;

    public string Code => FirstExtended is { } ext ? $"0x{General:X2}/0x{ext:X4}" : $"0x{General:X2}";

    public string Description => CipErrors.Describe(General, FirstExtended);

    public override string ToString() => $"CIP {Code}: {Description}";
}

/// <summary>Result of a direct CIP read (Read Tag).</summary>
public sealed record CipReadResult(CipStatus Status, ushort? DataType, byte[] Data);

/// <summary>
/// Minimal CIP client (explicit EtherNet/IP, unconnected): RegisterSession + Read Tag (0x4C),
/// routed through the Path with Unconnected Send (0x52) when there is a backplane (ControlLogix/CompactLogix).
/// Used to get the exact General/Extended Status the controller returns, which libplctag does not expose.
/// </summary>
public static class CipClient
{
    private const ushort CmdRegisterSession = 0x0065;
    private const ushort CmdSendRRData = 0x006F;

    /// <summary>Opens an EtherNet/IP session and returns the session handle (quick connectivity test).</summary>
    public static async Task<uint> RegisterSessionAsync(string host, int port, int timeoutMs,
        Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        using var tcp = new TcpClient { NoDelay = true };
        using var cts = Timeout(ct, timeoutMs);
        await tcp.ConnectAsync(host, port > 0 ? port : 44818, cts.Token).ConfigureAwait(false);
        return await RegisterAsync(tcp.GetStream(), log, cts.Token).ConfigureAwait(false);
    }

    /// <summary>Reads a tag by its symbolic name and returns the exact CIP status (success or error).</summary>
    public static async Task<CipReadResult> ReadTagAsync(string host, int port, string path, string tagName, int timeoutMs,
        Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        using var tcp = new TcpClient { NoDelay = true };
        using var cts = Timeout(ct, timeoutMs);
        await tcp.ConnectAsync(host, port > 0 ? port : 44818, cts.Token).ConfigureAwait(false);
        var stream = tcp.GetStream();

        var session = await RegisterAsync(stream, log, cts.Token).ConfigureAwait(false);

        var readTag = BuildReadTag(tagName);
        var route = ParseRoutePath(path);
        var message = route.Length == 0 ? readTag : BuildUnconnectedSend(readTag, route);

        var reply = await SendRRDataAsync(stream, session, message, $"CIP Read Tag '{tagName}'" + (route.Length > 0 ? $" via Path {path}" : string.Empty),
            log, cts.Token).ConfigureAwait(false);
        return ParseReply(reply);
    }

    // ===================== Building the messages =====================

    /// <summary>Read Tag (0x4C): ANSI symbolic path (0x91) + array indexes + element count = 1.</summary>
    public static byte[] BuildReadTag(string tagName)
    {
        var path = BuildSymbolicPath(tagName);
        var message = new List<byte> { 0x4C, (byte)(path.Length / 2) };
        message.AddRange(path);
        message.Add(0x01);
        message.Add(0x00);
        return message.ToArray();
    }

    /// <summary>Converts "Program:Main.Tag[3].Member" into symbolic/element segments. A trailing ".N" (bit) is ignored.</summary>
    public static byte[] BuildSymbolicPath(string tagName)
    {
        var bytes = new List<byte>();
        var parts = tagName.Trim().Split('.');
        for (var p = 0; p < parts.Length; p++)
        {
            var part = parts[p];
            if (p > 0 && part.Length > 0 && part.All(char.IsDigit)) break; // bit access: reads the whole word

            var bracket = part.IndexOf('[');
            var name = bracket >= 0 ? part[..bracket] : part;
            var ascii = Encoding.ASCII.GetBytes(name);
            bytes.Add(0x91);
            bytes.Add((byte)ascii.Length);
            bytes.AddRange(ascii);
            if (ascii.Length % 2 == 1) bytes.Add(0x00);

            if (bracket < 0) continue;
            var close = part.IndexOf(']', bracket);
            var indexes = part[(bracket + 1)..(close > bracket ? close : part.Length)]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var text in indexes)
            {
                var index = uint.Parse(text, CultureInfo.InvariantCulture);
                if (index <= 0xFF)
                {
                    bytes.Add(0x28);
                    bytes.Add((byte)index);
                }
                else if (index <= 0xFFFF)
                {
                    bytes.Add(0x29);
                    bytes.Add(0x00);
                    bytes.Add((byte)index);
                    bytes.Add((byte)(index >> 8));
                }
                else
                {
                    bytes.Add(0x2A);
                    bytes.Add(0x00);
                    var buffer = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(buffer, index);
                    bytes.AddRange(buffer);
                }
            }
        }
        return bytes.ToArray();
    }

    /// <summary>Path in libplctag format ("1,0" = backplane, slot 0) as port segments.</summary>
    public static byte[] ParseRoutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Array.Empty<byte>();
        var bytes = new List<byte>();
        foreach (var item in path.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!byte.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                return Array.Empty<byte>(); // IP address or unsupported format: send directly
            bytes.Add(value);
        }
        if (bytes.Count % 2 == 1) bytes.Add(0x00);
        return bytes.ToArray();
    }

    /// <summary>Unconnected Send (0x52) to the Connection Manager, carrying the message to the CPU through the Path.</summary>
    public static byte[] BuildUnconnectedSend(byte[] embedded, byte[] route)
    {
        var message = new List<byte>
        {
            0x52, 0x02, 0x20, 0x06, 0x24, 0x01, // service + path: class 0x06 (Connection Manager), instance 1
            0x0A, 0x0E                          // prioridade/time tick e timeout ticks
        };
        message.Add((byte)embedded.Length);
        message.Add((byte)(embedded.Length >> 8));
        message.AddRange(embedded);
        if (embedded.Length % 2 == 1) message.Add(0x00);
        message.Add((byte)(route.Length / 2));
        message.Add(0x00);
        message.AddRange(route);
        return message.ToArray();
    }

    // ===================== Encapsulamento =====================

    private static async Task<uint> RegisterAsync(NetworkStream stream, Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        var data = new byte[] { 0x01, 0x00, 0x00, 0x00 }; // protocol version 1, options 0
        var (header, _) = await ExchangeAsync(stream, Encapsulate(CmdRegisterSession, 0, data), "EtherNet/IP RegisterSession", log, ct)
            .ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
    }

    private static async Task<byte[]> SendRRDataAsync(NetworkStream stream, uint session, byte[] cip, string description,
        Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        var data = new byte[16 + cip.Length];
        // interface handle (4) = 0 · timeout (2) = 10 · 2 items: null address + unconnected data (0x00B2)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 0x00B2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)cip.Length);
        cip.CopyTo(data, 16);

        var (_, payload) = await ExchangeAsync(stream, Encapsulate(CmdSendRRData, session, data), description, log, ct).ConfigureAwait(false);

        // payload: interface (4) + timeout (2) + item count (2) + items (type 2, length 2, data)
        if (payload.Length < 8) throw new InvalidDataException(R.T("Eip.RespostaSendRRDataMuitoCurta"));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6));
        var pos = 8;
        for (var i = 0; i < count && pos + 4 <= payload.Length; i++)
        {
            var type = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(pos));
            var length = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(pos + 2));
            pos += 4;
            if (type == 0x00B2 && pos + length <= payload.Length) return payload.AsSpan(pos, length).ToArray();
            pos += length;
        }
        throw new InvalidDataException(R.T("Eip.RespostaSendRRDataSemDadosCIP"));
    }

    private static byte[] Encapsulate(ushort command, uint session, byte[] data)
    {
        var packet = new byte[24 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, command);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), (ushort)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), session);
        Encoding.ASCII.GetBytes("FldProbe").CopyTo(packet, 12); // sender context
        data.CopyTo(packet, 24);
        return packet;
    }

    private static async Task<(byte[] Header, byte[] Data)> ExchangeAsync(NetworkStream stream, byte[] request, string description,
        Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        log?.Invoke(FrameDirection.Tx, request, description);
        await stream.WriteAsync(request, ct).ConfigureAwait(false);

        var header = new byte[24];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
        var status = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        log?.Invoke(FrameDirection.Rx, header.Concat(data).ToArray(), R.F("Eip.RespostaBytesDeDadosStatus", length, status));

        if (status != 0) throw new InvalidDataException(CipErrors.DescribeEncapsulation(status));
        return (header, data);
    }

    /// <summary>CIP reply: service|0x80, reserved, General Status, Extended size (words), Extended, data.</summary>
    public static CipReadResult ParseReply(byte[] reply)
    {
        if (reply.Length < 4) throw new InvalidDataException(R.T("Eip.RespostaCIPMuitoCurta"));
        var general = reply[2];
        var extendedWords = reply[3];
        var extended = new List<ushort>();
        var pos = 4;
        for (var i = 0; i < extendedWords && pos + 2 <= reply.Length; i++, pos += 2)
            extended.Add(BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(pos)));

        var status = new CipStatus(general, extended);
        if (!status.IsSuccess && general != 0x06) return new CipReadResult(status, null, Array.Empty<byte>());

        ushort? dataType = reply.Length >= pos + 2 ? BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(pos)) : null;
        var start = pos + 2;
        if (dataType == 0x02A0) start += 2; // structure: type 0x02A0 + structure handle
        var data = start <= reply.Length ? reply.AsSpan(start).ToArray() : Array.Empty<byte>();
        return new CipReadResult(status, dataType, data);
    }

    private static CancellationTokenSource Timeout(CancellationToken ct, int timeoutMs)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Max(1000, timeoutMs));
        return cts;
    }
}

/// <summary>Translation of CIP error codes (ODVA, Volume 1, Appendix B) and the most common extended codes.</summary>
public static class CipErrors
{
    private static Dictionary<byte, string> General => new()
    {
        [0x00] = R.T("Eip.Cip.E01"),
        [0x01] = R.T("Eip.Cip.E02"),
        [0x02] = R.T("Eip.Cip.E03"),
        [0x03] = R.T("Eip.Cip.E04"),
        [0x04] = R.T("Eip.Cip.E05"),
        [0x05] = R.T("Eip.Cip.E06"),
        [0x06] = R.T("Eip.Cip.E07"),
        [0x07] = R.T("Eip.Cip.E08"),
        [0x08] = R.T("Eip.Cip.E09"),
        [0x09] = R.T("Eip.Cip.E10"),
        [0x0A] = R.T("Eip.Cip.E11"),
        [0x0B] = R.T("Eip.Cip.E12"),
        [0x0C] = R.T("Eip.Cip.E13"),
        [0x0D] = R.T("Eip.Cip.E14"),
        [0x0E] = R.T("Eip.Cip.E15"),
        [0x0F] = R.T("Eip.Cip.E16"),
        [0x10] = R.T("Eip.Cip.E17"),
        [0x11] = R.T("Eip.Cip.E18"),
        [0x13] = R.T("Eip.Cip.E19"),
        [0x14] = R.T("Eip.Cip.E20"),
        [0x15] = R.T("Eip.Cip.E21"),
        [0x1E] = R.T("Eip.Cip.E22"),
        [0x1F] = R.T("Eip.Cip.E23"),
        [0x20] = R.T("Eip.Cip.E24"),
        [0x26] = R.T("Eip.Cip.E25"),
        [0xFF] = R.T("Eip.Cip.E26")
    };

    private static Dictionary<ushort, string> ConnectionManager => new()
    {
        [0x0100] = R.T("Eip.Cip.E27"),
        [0x0106] = R.T("Eip.Cip.E28"),
        [0x0107] = R.T("Eip.Cip.E29"),
        [0x0109] = R.T("Eip.Cip.E30"),
        [0x0111] = R.T("Eip.Cip.E31"),
        [0x0113] = R.T("Eip.Cip.E32"),
        [0x0114] = R.T("Eip.Cip.E33"),
        [0x0115] = R.T("Eip.Cip.E34"),
        [0x0116] = R.T("Eip.Cip.E35"),
        [0x0203] = R.T("Eip.Cip.E36"),
        [0x0204] = R.T("Eip.Cip.E37"),
        [0x0205] = R.T("Eip.Cip.E38"),
        [0x0311] = R.T("Eip.Cip.E39"),
        [0x0312] = R.T("Eip.Cip.E40"),
        [0x0315] = R.T("Eip.Cip.E41")
    };

    private static Dictionary<ushort, string> Logix => new()
    {
        [0x2101] = R.T("Eip.Cip.E42"),
        [0x2104] = R.T("Eip.Cip.E43"),
        [0x2105] = R.T("Eip.Cip.E44"),
        [0x2107] = R.T("Eip.Cip.E45")
    };

    public static string Describe(byte general, ushort? extended)
    {
        var text = General.TryGetValue(general, out var g) ? g : R.F("Eip.Codigo0xDesconhecido", general);
        if (extended is not { } ext) return text;

        if (general == 0x01 && ConnectionManager.TryGetValue(ext, out var cm)) return $"{text}: {cm}";
        if (general == 0xFF && Logix.TryGetValue(ext, out var lx)) return lx;
        return R.F("Eip.Estendido0x", text, ext);
    }

    /// <summary>Short, practical message for the user, with the CIP code at the end.</summary>
    public static string Hint(CipStatus status, string tagName)
    {
        var ext = status.FirstExtended;
        var text = (status.General, ext) switch
        {
            (0x05, _) => R.F("Eip.OTagNaoExisteNo", tagName),
            (0x04 or 0x26, _) => R.F("Eip.NomeDeTagInvalidoConfira", tagName),
            (0xFF, 0x2105 or 0x2104) => R.F("Eip.IndiceForaDaFaixaEm", tagName),
            (0xFF, 0x2107) => R.T("Eip.OTipoDeDadoNao"),
            (0xFF, 0x2101) => R.T("Eip.AChaveModoDoCLP"),
            (0x0F, _) => R.F("Eip.SemPermissaoParaAcessarExternal", tagName),
            (0x01, 0x0311 or 0x0312 or 0x0315) => R.F("Eip.PathInvalidoAteACPU", ConnectionManager[ext!.Value]),
            (0x01, 0x0204) => R.T("Eip.ACPUIndicadaNoPath"),
            (0x01, 0x0113) => R.T("Eip.OCLPEstaSemConexoes"),
            (0x08, _) => R.T("Eip.OCLPNaoSuportaEste"),
            _ => Capitalize(Describe(status.General, ext))
        };
        return $"{text} [CIP {status.Code}]";
    }

    /// <summary>Errors that do not change on their own: retrying every cycle is pointless.</summary>
    public static bool IsPermanent(CipStatus status) => (status.General, status.FirstExtended) switch
    {
        (0x04 or 0x05 or 0x0F or 0x26, _) => true,
        (0xFF, 0x2104 or 0x2105 or 0x2107) => true,
        (0x01, 0x0311 or 0x0312 or 0x0315) => true,
        _ => false
    };

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string DescribeEncapsulation(uint status) => status switch
    {
        0x0001 => R.T("Eip.EncapsulamentoEtherNetIPComandoInvalido"),
        0x0002 => R.T("Eip.EncapsulamentoEtherNetIPOEquipamento"),
        0x0003 => R.T("Eip.EncapsulamentoEtherNetIPDadosMal"),
        0x0064 => R.T("Eip.EncapsulamentoEtherNetIPSessaoInvalida"),
        0x0065 => R.T("Eip.EncapsulamentoEtherNetIPTamanhoDe"),
        0x0069 => R.T("Eip.EncapsulamentoEtherNetIPVersaoDe"),
        _ => R.F("Eip.EncapsulamentoEtherNetIPStatus0x", status)
    };

    /// <summary>CIP/Logix data type name.</summary>
    public static string TypeName(ushort type) => type switch
    {
        0x00C1 => "BOOL",
        0x00C2 => "SINT",
        0x00C3 => "INT",
        0x00C4 => "DINT",
        0x00C5 => "LINT",
        0x00C6 => "USINT",
        0x00C7 => "UINT",
        0x00C8 => "UDINT",
        0x00CA => "REAL",
        0x00CB => "LREAL",
        0x00D3 => "DWORD",
        0x02A0 => R.T("Eip.EstruturaUDTSTRING"),
        _ => $"0x{type:X4}"
    };
}
