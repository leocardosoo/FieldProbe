using System.Globalization;
using System.Net.Sockets;
using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.Siemens;

/// <summary>CPU identification (SZL 0x0011 and 0x001C).</summary>
public sealed record S7Identity(string? TypeName, string? OrderNumber, string? Firmware, string? SerialNumber, string? PlcName)
{
    public override string ToString()
    {
        var parts = new List<string> { string.IsNullOrEmpty(TypeName) ? "Siemens S7" : $"Siemens {TypeName}" };
        if (!string.IsNullOrEmpty(OrderNumber)) parts.Add(OrderNumber);
        if (!string.IsNullOrEmpty(Firmware)) parts.Add($"FW {Firmware}");
        if (!string.IsNullOrEmpty(SerialNumber)) parts.Add($"S/N {SerialNumber}");
        if (!string.IsNullOrEmpty(PlcName)) parts.Add(R.F("S7.Nome", PlcName));
        return string.Join(" · ", parts);
    }
}

public enum S7CpuMode
{
    Unknown,
    Run,
    Stop,
    Startup,
    Hold
}

/// <summary>An event from the CPU diagnostic buffer.</summary>
public sealed record S7DiagnosticEvent(ushort EventId, DateTime? Timestamp, string Description, DiagnosticSeverity Severity);

/// <summary>Error returned by the CPU on an SZL read (e.g. list not supported).</summary>
public sealed class S7SzlException : Exception
{
    public S7SzlException(ushort szlId, byte returnCode)
        : base(R.F("S7.ACPUNaoForneceuA", szlId, returnCode, (returnCode == 0x0A ? R.T("S7.ListaNaoDisponivelNestaCPU") : string.Empty)))
    {
        SzlId = szlId;
        ReturnCode = returnCode;
    }

    public ushort SzlId { get; }
    public byte ReturnCode { get; }
}

/// <summary>
/// Dedicated S7 connection (ISO-on-TCP) to read the CPU system lists (SZL): identification, operating mode
/// and diagnostic buffer. It is the same kind of read TIA Portal does in "Online &amp; Diagnostics":
/// it reads and writes no process data and does not depend on PUT/GET access.
/// </summary>
public sealed class S7SystemClient : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private NetworkStream? _stream;
    private readonly int _timeoutMs;
    private readonly Action<FrameDirection, byte[], string>? _log;
    private ushort _pduRef = 1;

    private S7SystemClient(TcpClient tcp, int timeoutMs, Action<FrameDirection, byte[], string>? log)
    {
        _tcp = tcp;
        _timeoutMs = timeoutMs;
        _log = log;
    }

    /// <summary>Opens the connection (COTP + Setup Communication). Throws if the CPU refuses the rack/slot.</summary>
    public static async Task<S7SystemClient> ConnectAsync(
        string host, int port, int rack, int slot, int timeoutMs, CancellationToken ct,
        Action<FrameDirection, byte[], string>? log = null)
    {
        var tcp = new TcpClient { NoDelay = true };
        var client = new S7SystemClient(tcp, Math.Max(1000, timeoutMs), log);
        try
        {
            using (var cts = client.Timeout(ct))
                await tcp.ConnectAsync(host, port > 0 ? port : 102, cts.Token).ConfigureAwait(false);
            client._stream = tcp.GetStream(); // only after connecting

            byte destination = (byte)((rack & 0x07) * 32 + (slot & 0x1F));
            byte[] cr =
            {
                0x03, 0x00, 0x00, 0x16,                     // TPKT (22 bytes)
                0x11, 0xE0, 0x00, 0x00, 0x00, 0x01, 0x00,   // COTP Connection Request
                0xC0, 0x01, 0x0A,                           // TPDU size 1024
                0xC1, 0x02, 0x01, 0x00,                     // Source TSAP
                0xC2, 0x02, 0x01, destination               // Destination TSAP: PG, rack/slot
            };
            var cc = await client.ExchangeAsync(cr, $"COTP Connection Request (rack {rack} / slot {slot})", ct).ConfigureAwait(false);
            if (cc.Length < 2 || cc[1] != 0xD0)
                throw new IOException(R.F("S7.ACPURecusouAConexao", rack, slot));

            byte[] setup =
            {
                0x03, 0x00, 0x00, 0x19, 0x02, 0xF0, 0x80,       // TPKT + COTP DT
                0x32, 0x01, 0x00, 0x00, 0x00, 0x00,             // S7 job
                0x00, 0x08, 0x00, 0x00,                         // parameters: 8 bytes, data: 0
                0xF0, 0x00, 0x00, 0x01, 0x00, 0x01, 0x01, 0xE0  // Setup Communication, PDU 480
            };
            var response = await client.ExchangeAsync(setup, "S7 Setup Communication", ct).ConfigureAwait(false);
            if (response.Length < 5 || response[3] != 0x32)
                throw new IOException(R.T("S7.RespostaInesperadaAoSetupCommunication"));

            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }

    // ===================== High-level information =====================

    /// <summary>Model, order code, firmware, serial and name (null if the CPU reports nothing).</summary>
    public async Task<S7Identity?> ReadIdentityAsync(CancellationToken ct)
    {
        string? orderNumber = null, firmware = null;
        foreach (var record in await ReadSzlAsync(0x0011, 0x0000, ct).ConfigureAwait(false))
        {
            if (record.Length < 28) continue;
            var index = (record[0] << 8) | record[1];
            if (index == 1) orderNumber = Ascii(record, 2, 20);
            if (record[24] == (byte)'V') firmware = $"V{record[25]}.{record[26]}.{record[27]}";
        }

        string? typeName = null, plcName = null, serial = null;
        try
        {
            foreach (var record in await ReadSzlAsync(0x001C, 0x0000, ct).ConfigureAwait(false))
            {
                if (record.Length < 4) continue;
                var index = (record[0] << 8) | record[1];
                var text = Ascii(record, 2, record.Length - 2);
                switch (index)
                {
                    case 1: plcName = text; break;
                    case 5: serial = text; break;
                    case 7: typeName = text; break;
                }
            }
        }
        catch (Exception ex) when (ex is S7SzlException or InvalidDataException)
        {
            // older CPUs do not have SZL 0x001C
        }

        if (orderNumber is null && firmware is null && typeName is null) return null;
        return new S7Identity(NullIfEmpty(typeName), NullIfEmpty(orderNumber), firmware, NullIfEmpty(serial), NullIfEmpty(plcName));
    }

    /// <summary>Current CPU operating mode (SZL 0x0424).</summary>
    public async Task<S7CpuMode> ReadCpuModeAsync(CancellationToken ct)
    {
        var records = await ReadSzlAsync(0x0424, 0x0000, ct).ConfigureAwait(false);
        if (records.Count == 0 || records[0].Length < 4) return S7CpuMode.Unknown;

        // Record: event (2) · ae (1) · bzu-id (1): bits 0-3 = current mode
        return (records[0][3] & 0x0F) switch
        {
            0x08 or 0x09 => S7CpuMode.Run,
            >= 0x01 and <= 0x04 => S7CpuMode.Stop,
            >= 0x05 and <= 0x07 => S7CpuMode.Startup,
            0x0A => S7CpuMode.Hold,
            _ => S7CpuMode.Unknown
        };
    }

    /// <summary>Latest diagnostic buffer events (SZL 0x01A0, index = count).</summary>
    public async Task<IReadOnlyList<S7DiagnosticEvent>> ReadDiagnosticBufferAsync(int maxEntries, CancellationToken ct)
    {
        var count = (ushort)Math.Clamp(maxEntries, 1, 20); // 20 bytes per event: fits in a 480-byte PDU
        var events = new List<S7DiagnosticEvent>();
        foreach (var record in await ReadSzlAsync(0x01A0, count, ct).ConfigureAwait(false))
        {
            if (record.Length < 20) continue;
            var id = (ushort)((record[0] << 8) | record[1]);
            if (id == 0) continue;
            events.Add(new S7DiagnosticEvent(id, ParseDateAndTime(record.AsSpan(12, 8)), DescribeEvent(id), EventSeverity(id)));
        }
        return events;
    }

    public static string DescribeMode(S7CpuMode mode) => mode switch
    {
        S7CpuMode.Run => "RUN",
        S7CpuMode.Stop => "STOP",
        S7CpuMode.Startup => R.T("S7.STARTUPPartida"),
        S7CpuMode.Hold => "HOLD",
        _ => R.T("S7.Desconhecido")
    };

    // ===================== DB existence test =====================

    /// <summary>Maximum items per Read Var request: fits even in a 240-byte PDU.</summary>
    public const int MaxProbeItems = 18;

    /// <summary>S7 per-item return codes (Read Var).</summary>
    public const byte ReturnOk = 0xFF;
    public const byte ReturnAccessDenied = 0x03;
    public const byte ReturnOutOfRange = 0x05;
    public const byte ReturnNotExist = 0x0A;

    /// <summary>
    /// Reads 1 byte from each position (DB, offset) in a single request and returns each item's return code:
    /// 0xFF = exists and was read · 0x0A = DB does not exist · 0x05 = offset past the end · 0x03 = access denied.
    /// </summary>
    public async Task<byte[]> ProbeDbBytesAsync(IReadOnlyList<(int Db, int Offset)> items, CancellationToken ct)
    {
        if (items.Count is 0 or > MaxProbeItems) throw new ArgumentOutOfRangeException(nameof(items));

        var parameters = new List<byte> { 0x04, (byte)items.Count };
        foreach (var (db, offset) in items)
        {
            var bitAddress = offset * 8;
            parameters.AddRange(new byte[]
            {
                0x12, 0x0A, 0x10, 0x02,                     // variable item · BYTE transport
                0x00, 0x01,                                 // 1 byte
                (byte)(db >> 8), (byte)db,                  // DB number
                0x84,                                       // DB area
                (byte)(bitAddress >> 16), (byte)(bitAddress >> 8), (byte)bitAddress
            });
        }

        var reference = _pduRef++;
        var s7 = new List<byte> { 0x32, 0x01, 0x00, 0x00, (byte)(reference >> 8), (byte)reference,
            (byte)(parameters.Count >> 8), (byte)parameters.Count, 0x00, 0x00 };
        s7.AddRange(parameters);

        var length = 4 + 3 + s7.Count;
        var request = new List<byte> { 0x03, 0x00, (byte)(length >> 8), (byte)length, 0x02, 0xF0, 0x80 };
        request.AddRange(s7);

        var body = await ExchangeAsync(request.ToArray(), R.F("S7.ReadVarTesteDeDB", items.Count), ct).ConfigureAwait(false);

        const int h = 3; // after COTP DT
        if (body.Length < h + 12 || body[h] != 0x32 || body[h + 1] != 0x03)
            throw new InvalidDataException(R.T("S7.RespostaS7InesperadaAoRead"));
        if (body[h + 10] != 0x00)
            throw new IOException(R.F("S7.OCLPRecusouALeitura2", body[h + 10], body[h + 11]));

        var paramLength = (body[h + 6] << 8) | body[h + 7];
        var pos = h + 12 + paramLength;
        var codes = new byte[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (pos + 4 > body.Length) throw new InvalidDataException(R.T("S7.RespostaReadVarIncompleta"));
            codes[i] = body[pos];
            var transport = body[pos + 1];
            var size = (body[pos + 2] << 8) | body[pos + 3];
            var dataBytes = codes[i] != ReturnOk ? 0 : transport is 0x03 or 0x04 or 0x05 ? (size + 7) / 8 : size;
            pos += 4 + dataBytes;
            if (dataBytes % 2 == 1 && i < items.Count - 1) pos++; // alinhamento
        }
        return codes;
    }

    // ===================== SZL read =====================

    /// <summary>Reads an SZL and returns the records.</summary>
    public async Task<List<byte[]>> ReadSzlAsync(ushort szlId, ushort index, CancellationToken ct)
    {
        var reference = _pduRef++;
        byte[] request =
        {
            0x03, 0x00, 0x00, 0x21, 0x02, 0xF0, 0x80,               // TPKT (33 bytes) + COTP DT
            0x32, 0x07, 0x00, 0x00, (byte)(reference >> 8), (byte)reference, // S7 userdata
            0x00, 0x08, 0x00, 0x08,                                 // parameters: 8 bytes, data: 8
            0x00, 0x01, 0x12, 0x04, 0x11, 0x44, 0x01, 0x00,         // CPU functions · Read SZL
            0xFF, 0x09, 0x00, 0x04,                                 // data: 4 bytes
            (byte)(szlId >> 8), (byte)szlId, (byte)(index >> 8), (byte)index
        };
        var body = await ExchangeAsync(request, R.F("S7.ReadSZL0xIndice0x", szlId, index), ct).ConfigureAwait(false);

        // body = COTP DT (3) + S7 userdata header (10) + parameters + data
        const int s7 = 3;
        if (body.Length < s7 + 10 || body[s7] != 0x32 || body[s7 + 1] != 0x07)
            throw new InvalidDataException(R.T("S7.RespostaS7Inesperada"));

        var paramLength = (body[s7 + 6] << 8) | body[s7 + 7];
        var data = s7 + 10 + paramLength;
        if (body.Length < data + 4) throw new InvalidDataException(R.T("S7.RespostaDeSZLSemDados"));
        if (body[data] != 0xFF) throw new S7SzlException(szlId, body[data]);
        if (body.Length < data + 12) return new List<byte[]>();

        var recordLength = (body[data + 8] << 8) | body[data + 9];
        var recordCount = (body[data + 10] << 8) | body[data + 11];
        var records = new List<byte[]>();
        var position = data + 12;
        for (var i = 0; i < recordCount && recordLength > 0 && position + recordLength <= body.Length; i++)
        {
            records.Add(body.AsSpan(position, recordLength).ToArray());
            position += recordLength;
        }
        return records;
    }

    private async Task<byte[]> ExchangeAsync(byte[] request, string description, CancellationToken ct)
    {
        var stream = _stream ?? throw new InvalidOperationException(R.T("S7.ConexaoDeDiagnosticoNaoAberta"));
        using var cts = Timeout(ct);
        _log?.Invoke(FrameDirection.Tx, request, description);
        await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);

        var tpkt = new byte[4];
        await stream.ReadExactlyAsync(tpkt, cts.Token).ConfigureAwait(false);
        var length = (tpkt[2] << 8) | tpkt[3];
        if (length is < 7 or > 4096) throw new InvalidDataException(R.T("S7.TPKTInvalido"));
        var body = new byte[length - 4];
        await stream.ReadExactlyAsync(body, cts.Token).ConfigureAwait(false);
        _log?.Invoke(FrameDirection.Rx, tpkt.Concat(body).ToArray(), R.F("S7.RespostaBytes", length));
        return body;
    }

    private CancellationTokenSource Timeout(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeoutMs);
        return cts;
    }

    // ===================== Diagnostic buffer =====================

    /// <summary>DATE_AND_TIME in BCD: YY MM DD hh mm ss mmm (3 digits) + weekday.</summary>
    private static DateTime? ParseDateAndTime(ReadOnlySpan<byte> bcd)
    {
        static int Bcd(byte b) => (b >> 4) * 10 + (b & 0x0F);
        try
        {
            var year = Bcd(bcd[0]);
            year += year >= 90 ? 1900 : 2000;
            var millis = Bcd(bcd[6]) * 10 + (bcd[7] >> 4);
            return new DateTime(year, Bcd(bcd[1]), Bcd(bcd[2]), Bcd(bcd[3]), Bcd(bcd[4]), Bcd(bcd[5]), millis);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static Dictionary<ushort, string> KnownEvents => new()
    {
        [0x4301] = R.T("S7.Ev.StopToStartup"),
        [0x4302] = R.T("S7.Ev.StartupToRun"),
        [0x4303] = R.T("S7.Ev.StopSwitch"),
        [0x4304] = R.T("S7.Ev.StopPg"),
        [0x4307] = R.T("S7.Ev.MemResetPg"),
        [0x4309] = R.T("S7.Ev.MemResetAuto"),
        [0x4562] = R.T("S7.Ev.StopProgError"),
        [0x4563] = R.T("S7.Ev.StopIoError"),
        [0x4568] = R.T("S7.Ev.StopCycle"),
        [0x457F] = "STOP por comando STOP",
        [0x2521] = R.T("S7.Ev.Bcd"),
        [0x2522] = R.T("S7.Ev.AreaRead"),
        [0x2523] = R.T("S7.Ev.AreaWrite"),
        [0x2942] = R.T("S7.Ev.IoRead"),
        [0x2943] = R.T("S7.Ev.IoWrite")
    };

    /// <summary>Event description: known text or the event class (top 4 bits of the ID).</summary>
    public static string DescribeEvent(ushort id)
    {
        if (KnownEvents.TryGetValue(id, out var known)) return $"{known} (ID 0x{id:X4})";

        var incoming = (id & 0x0100) != 0;
        var cls = (id >> 12) switch
        {
            0x1 => R.T("S7.InicioDeBlocoDeOrganizacao"),
            0x2 => R.T("S7.ErroSincronoProgramacaoOuAcesso"),
            0x3 => incoming ? R.T("S7.ErroDiagnosticoDeModuloEntrando") : R.T("S7.ErroDiagnosticoDeModuloSaindo"),
            0x4 => R.T("S7.MudancaDeModoDaCPU"),
            0x5 => R.T("S7.MensagemDeModoDeOperacao"),
            0x6 => R.T("S7.EventoDeComunicacao"),
            0x7 => R.T("S7.EventoDeSistemaHF"),
            0x8 => R.T("S7.DiagnosticoDeModulo"),
            0x9 or 0xA or 0xB => R.T("S7.EventoDefinidoPeloUsuario"),
            _ => R.T("S7.Evento")
        };
        return R.F("S7.ID0xVejaOTexto", cls, id);
    }

    private static DiagnosticSeverity EventSeverity(ushort id) => id switch
    {
        0x4301 or 0x4302 or 0x4307 => DiagnosticSeverity.Info,
        _ when (id >> 12) == 0x4 => DiagnosticSeverity.Warning,
        _ when (id >> 12) == 0x2 => DiagnosticSeverity.Warning,
        _ when (id >> 12) == 0x3 && (id & 0x0100) != 0 => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Info
    };

    private static string Ascii(byte[] buffer, int offset, int count)
    {
        count = Math.Min(count, buffer.Length - offset);
        return count <= 0 ? string.Empty : Encoding.ASCII.GetString(buffer, offset, count).Trim('\0', ' ');
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    internal static string FormatTime(DateTime? time) =>
        time?.ToString(R.T("S7.DdMMYyyyHHMm"), CultureInfo.CurrentCulture) ?? R.T("S7.SemData");
}
