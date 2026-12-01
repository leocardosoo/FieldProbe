using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.Omron;

/// <summary>CPU state read by command 06 01 (Controller Status Read).</summary>
public sealed record FinsStatus(byte Status, byte Mode, ushort FatalFlags, ushort NonFatalFlags, string ErrorMessage)
{
    public string ModeText => Mode switch
    {
        0x00 => "PROGRAM",
        0x02 => "MONITOR",
        0x04 => "RUN",
        _ => R.F("Fins.Modo0x", Mode)
    };

    public bool IsStopped => Mode == 0x00 || Status == 0x00;
}

/// <summary>
/// Omron FINS client over TCP (with the FINS/TCP handshake that assigns the nodes) or UDP (nodes from the IP).
/// Supports CS1, CJ1/CJ2, CP1L-E/CP1H (with Ethernet) and NJ/NX through the FINS port.
/// </summary>
public sealed class FinsClient : IDisposable
{
    public const byte MrcMemory = 0x01;
    public const byte SrcRead = 0x01;
    public const byte SrcWrite = 0x02;
    public const byte MrcController = 0x05;
    public const byte MrcStatus = 0x06;

    /// <summary>Maximum words per read (CS/CJ accept 999; margin for CP).</summary>
    public const int MaxWords = 990;

    private static readonly byte[] Magic = "FINS"u8.ToArray();

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _host;
    private readonly int _port;
    private readonly int _timeoutMs;
    private readonly bool _udp;
    private readonly byte _network;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private UdpClient? _udpClient;
    private byte _sid;

    public FinsClient(string host, int port, int timeoutMs, bool udp, byte network, byte plcNode, byte pcNode)
    {
        _host = host;
        _port = port;
        _timeoutMs = Math.Max(300, timeoutMs);
        _udp = udp;
        _network = network;
        PlcNode = plcNode;
        PcNode = pcNode;
    }

    /// <summary>PLC FINS node (over TCP it comes from the handshake; over UDP it is the configured one or the last number of the IP).</summary>
    public byte PlcNode { get; private set; }

    /// <summary>FINS node of this PC (over TCP it is assigned by the PLC).</summary>
    public byte PcNode { get; private set; }

    public bool IsUdp => _udp;

    public event Action<FrameDirection, byte[], string>? Frame;

    public bool IsConnected => _udp ? _udpClient is not null : _tcp?.Connected == true && _stream is not null;

    public async Task ConnectAsync(CancellationToken ct)
    {
        Close();
        if (_udp)
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                udp.Connect(_host, _port);
            }
            catch
            {
                udp.Dispose();
                throw;
            }
            _udpClient = udp;
            // Not configured: PLC node = last number of the PLC IP; PC node = last number of this PC's IP
            if (PlcNode == 0 && IPAddress.TryParse(_host, out var plcIp)) PlcNode = plcIp.GetAddressBytes()[^1];
            if (PcNode == 0 && udp.Client.LocalEndPoint is IPEndPoint local) PcNode = local.Address.GetAddressBytes()[^1];
            if (PcNode == PlcNode) PcNode = (byte)(PcNode == 254 ? 253 : PcNode + 1);
            return;
        }

        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeoutMs);
        try
        {
            await tcp.ConnectAsync(_host, _port, cts.Token).ConfigureAwait(false);
            _tcp = tcp;
            _stream = tcp.GetStream();

            // FINS/TCP handshake: requests a node (0 = the PLC chooses) and gets the PC and PLC nodes
            var request = TcpPacket(0, BitConverterBE(PcNode));
            Frame?.Invoke(FrameDirection.Tx, request, R.F("Fins.FINSTCPPedidoDeNo", (PcNode == 0 ? R.T("Fins.Automatico") : PcNode.ToString())));
            await _stream.WriteAsync(request, cts.Token).ConfigureAwait(false);
            var (command, error, body, raw) = await ReadTcpPacketAsync(_stream, cts.Token).ConfigureAwait(false);
            Frame?.Invoke(FrameDirection.Rx, raw, error == 0 && body.Length >= 8
                ? R.F("Fins.FINSTCPNosAtribuidosPC", body[3], body[7])
                : $"FINS/TCP · ERRO {FinsException.DescribeTcp(error)}");
            if (error != 0) throw new IOException(R.F("Fins.OCLPRecusouAConexao", FinsException.DescribeTcp(error)));
            if (command != 1 || body.Length < 8) throw new InvalidDataException(R.T("Fins.RespostaInesperadaNoHandshakeFINS"));
            PcNode = body[3];
            PlcNode = body[7];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Close();
            tcp.Dispose();
            throw new TimeoutException(R.F("Fins.TimeoutAoConectarEmConfira", _host, _port));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            Close();
            tcp.Dispose();
            throw new IOException(R.F("Fins.ConexaoRecusadaEmOEquipamento", _host, _port), ex);
        }
        catch
        {
            Close();
            tcp.Dispose();
            throw;
        }
    }

    // ===================== Comandos =====================

    /// <summary>Reads words (each big-endian, as the PLC returns them).</summary>
    public async Task<ushort[]> ReadWordsAsync(FinsArea area, int address, int count, CancellationToken ct)
    {
        if (count is < 1 or > MaxWords) throw new ArgumentOutOfRangeException(nameof(count), R.F("Fins.De1APalavrasPor", MaxWords));
        var data = await SendAsync(MrcMemory, SrcRead, MemoryParams(area.WordCode, address + area.AddressOffset, 0, count),
            R.F("Fins.LeituraPalavraS", area.Prefix, address, count), ct).ConfigureAwait(false);
        if (data.Length < count * 2) throw new InvalidDataException(R.F("Fins.RespostaCurtaEsperavaBytesVieram", count * 2, data.Length));
        var words = new ushort[count];
        for (var i = 0; i < count; i++) words[i] = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i * 2));
        return words;
    }

    public async Task<bool> ReadBitAsync(FinsArea area, int address, int bit, CancellationToken ct)
    {
        var data = await SendAsync(MrcMemory, SrcRead, MemoryParams(area.BitCode, address + area.AddressOffset, bit, 1),
            R.F("Fins.Leitura", Name(area, address), bit), ct).ConfigureAwait(false);
        if (data.Length < 1) throw new InvalidDataException(R.T("Fins.RespostaSemDados"));
        return data[0] != 0;
    }

    public Task WriteWordsAsync(FinsArea area, int address, ushort[] words, CancellationToken ct)
    {
        var parameters = MemoryParams(area.WordCode, address + area.AddressOffset, 0, words.Length);
        var body = new byte[parameters.Length + words.Length * 2];
        parameters.CopyTo(body, 0);
        for (var i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(parameters.Length + i * 2), words[i]);
        return SendAsync(MrcMemory, SrcWrite, body, R.F("Fins.EscritaPalavraS", Name(area, address), words.Length), ct);
    }

    public Task WriteBitAsync(FinsArea area, int address, int bit, bool value, CancellationToken ct)
    {
        var parameters = MemoryParams(area.BitCode, address + area.AddressOffset, bit, 1);
        var body = new byte[parameters.Length + 1];
        parameters.CopyTo(body, 0);
        body[^1] = value ? (byte)1 : (byte)0;
        return SendAsync(MrcMemory, SrcWrite, body, R.F("Fins.Escrita", Name(area, address), bit, (value ? "ON" : "OFF")), ct);
    }

    /// <summary>CPU model and version (command 05 01 · Controller Data Read).</summary>
    public async Task<(string Model, string Version)> ReadModelAsync(CancellationToken ct)
    {
        var data = await SendAsync(MrcController, 0x01, Array.Empty<byte>(), R.T("Fins.LeituraDoModeloDaCPU"), ct).ConfigureAwait(false);
        if (data.Length < 20) throw new InvalidDataException(R.T("Fins.RespostaDoModeloDaCPU"));
        var model = Encoding.ASCII.GetString(data, 0, 20).Trim('\0', ' ');
        var version = data.Length >= 40 ? Encoding.ASCII.GetString(data, 20, 20).Trim('\0', ' ') : string.Empty;
        return (model, version);
    }

    /// <summary>CPU operating state (command 06 01 · Controller Status Read).</summary>
    public async Task<FinsStatus> ReadStatusAsync(CancellationToken ct)
    {
        var data = await SendAsync(MrcStatus, 0x01, Array.Empty<byte>(), R.T("Fins.LeituraDoEstadoDaCPU"), ct).ConfigureAwait(false);
        if (data.Length < 6) throw new InvalidDataException(R.T("Fins.RespostaDoEstadoDaCPU"));
        var message = data.Length >= 26 ? Encoding.ASCII.GetString(data, 10, 16).Trim('\0', ' ') : string.Empty;
        return new FinsStatus(data[0], data[1], BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)),
            BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4)), message);
    }

    private static string Name(FinsArea area, int address) => area.Prefix == "CIO" ? address.ToString() : area.Prefix + address;

    private static byte[] MemoryParams(byte areaCode, int address, int bit, int count)
    {
        var p = new byte[6];
        p[0] = areaCode;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(1), (ushort)address);
        p[3] = (byte)bit;
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(4), (ushort)count);
        return p;
    }

    // ===================== Frames =====================

    /// <summary>FINS header (10 bytes) + MRC/SRC + parameters.</summary>
    public byte[] BuildFrame(byte mrc, byte src, byte[] parameters, byte sid)
    {
        var frame = new byte[12 + parameters.Length];
        frame[0] = 0x80;          // ICF: command, response required
        frame[1] = 0x00;          // RSV
        frame[2] = 0x02;          // GCT: up to 2 network bridges
        frame[3] = _network;      // DNA: destination network (0 = local)
        frame[4] = PlcNode;       // DA1: PLC node
        frame[5] = 0x00;          // DA2: unidade (0 = CPU)
        frame[6] = 0x00;          // SNA: source network
        frame[7] = PcNode;        // SA1: this PC's node
        frame[8] = 0x00;          // SA2
        frame[9] = sid;           // SID: request number
        frame[10] = mrc;
        frame[11] = src;
        parameters.CopyTo(frame, 12);
        return frame;
    }

    private static byte[] BitConverterBE(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }

    /// <summary>FINS/TCP packet: "FINS" + length + command + error + data.</summary>
    private static byte[] TcpPacket(uint command, byte[] payload)
    {
        var packet = new byte[16 + payload.Length];
        Magic.CopyTo(packet, 0);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), (uint)(8 + payload.Length));
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), command);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), 0);
        payload.CopyTo(packet, 16);
        return packet;
    }

    private static async Task<(uint Command, uint Error, byte[] Body, byte[] Raw)> ReadTcpPacketAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[16];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (!header.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException(R.F("Fins.RespostaNaoEFINSTCP", header[0], header[1], header[2], header[3]));
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if (length < 8 || length > 4096) throw new InvalidDataException(R.F("Fins.ComprimentoFINSTCPInvalido", length));
        var body = new byte[length - 8];
        await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        var raw = new byte[header.Length + body.Length];
        header.CopyTo(raw, 0);
        body.CopyTo(raw, header.Length);
        return (BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)), BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12)), body, raw);
    }

    private async Task<byte[]> SendAsync(byte mrc, byte src, byte[] parameters, string description, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sid = unchecked(++_sid);
            var frame = BuildFrame(mrc, src, parameters, sid);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeoutMs);
            try
            {
                byte[] response;
                if (_udp)
                {
                    var udp = _udpClient ?? throw new IOException(R.T("Fins.NaoConectado"));
                    Frame?.Invoke(FrameDirection.Tx, frame, description);
                    await udp.SendAsync(frame, cts.Token).ConfigureAwait(false);
                    while (true)
                    {
                        var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                        Frame?.Invoke(FrameDirection.Rx, result.Buffer, ResponseText(result.Buffer, 0));
                        if (result.Buffer.Length >= 14 && result.Buffer[9] == sid) { response = result.Buffer; break; }
                    }
                }
                else
                {
                    var stream = _stream ?? throw new IOException(R.T("Fins.NaoConectado"));
                    var packet = TcpPacket(2, frame);
                    Frame?.Invoke(FrameDirection.Tx, packet, description);
                    await stream.WriteAsync(packet, cts.Token).ConfigureAwait(false);
                    var (command, error, body, raw) = await ReadTcpPacketAsync(stream, cts.Token).ConfigureAwait(false);
                    Frame?.Invoke(FrameDirection.Rx, raw, error != 0 ? $"FINS/TCP · ERRO {FinsException.DescribeTcp(error)}" : ResponseText(body, 0));
                    if (error != 0) throw new IOException(R.F("Fins.ErroFINSTCP", FinsException.DescribeTcp(error)));
                    if (command != 2) throw new InvalidDataException(R.F("Fins.ComandoFINSTCPInesperadoNa", command));
                    response = body;
                }

                if (response.Length < 14) throw new InvalidDataException(R.T("Fins.RespostaFINSCurtaDemais"));
                if (response[9] != sid) throw new InvalidDataException(R.F("Fins.SIDDivergenteEnviadoRecebido", sid, response[9]));
                var (code, relay, _, _) = FinsException.Split(response[12], response[13]);
                if (code != 0) throw new FinsException(code, description + (relay ? R.T("Fins.ErroDeRepasseNaRede") : string.Empty));
                return response[14..];
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (!_udp) Close();
                throw new TimeoutException(_udp
                    ? R.F("Fins.SemRespostaDoCLPEm", _timeoutMs, PlcNode, PcNode)
                    : R.F("Fins.SemRespostaDoCLPEm2", _timeoutMs));
            }
            catch (InvalidDataException)
            {
                if (!_udp) Close();
                throw;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException && !_udp)
            {
                Close();
                throw new IOException(R.F("Fins.ConexaoPerdida", ErrorText.Of(ex)), ex);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Short reply text for the log (end code).</summary>
    private static string ResponseText(byte[] frame, int offset)
    {
        if (frame.Length < offset + 14) return R.T("Fins.RespostaFINS");
        var (code, _, nonFatal, fatal) = FinsException.Split(frame[offset + 12], frame[offset + 13]);
        var flags = fatal ? R.T("Fins.CPUComERROFATAL") : nonFatal ? R.T("Fins.CPUComErroNaoFatal") : string.Empty;
        return code == 0
            ? R.F("Fins.RespostaOKByteSDe", frame.Length - offset - 14, flags)
            : $"ERRO 0x{code:X4} · {FinsException.Describe(code)}{flags}";
    }

    private void Close()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _udpClient?.Dispose();
        _stream = null;
        _tcp = null;
        _udpClient = null;
    }

    public void Dispose() => Close();
}
