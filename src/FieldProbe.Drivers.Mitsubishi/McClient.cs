using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.Mitsubishi;

/// <summary>
/// MC Protocol (SLMP) client with binary 3E frames over TCP.
/// Supports Q/L, iQ-R and iQ-F (FX5) with the port configured as "MC Protocol / SLMP", Binary code.
/// </summary>
public sealed class McClient : IDisposable
{
    public const ushort CmdBatchRead = 0x0401;
    public const ushort CmdBatchWrite = 0x1401;
    public const ushort CmdReadCpuModel = 0x0101;
    public const ushort SubWord = 0x0000;
    public const ushort SubBit = 0x0001;

    /// <summary>Per-request limits (the smallest among the supported series).</summary>
    public const int MaxWordPoints = 960;
    public const int MaxBitPoints = 3584;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _host;
    private readonly int _port;
    private readonly int _timeoutMs;
    private readonly byte _network;
    private readonly byte _station;
    private readonly McSeries _series;
    private TcpClient? _tcp;
    private NetworkStream? _stream;

    public McClient(string host, int port, int timeoutMs, byte network, byte station, McSeries series)
    {
        _host = host;
        _port = port;
        _timeoutMs = Math.Max(300, timeoutMs);
        _network = network;
        _station = station;
        _series = series;
    }

    /// <summary>Raw frame (TX/RX) + description, for the log.</summary>
    public event Action<FrameDirection, byte[], string>? Frame;

    public bool IsConnected => _tcp?.Connected == true && _stream is not null;

    public async Task ConnectAsync(CancellationToken ct)
    {
        Close();
        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeoutMs);
        try
        {
            await tcp.ConnectAsync(_host, _port, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TimeoutException(R.F("Mc.TimeoutAoConectarEmConfira", _host, _port));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            tcp.Dispose();
            throw new IOException(
                R.F("Mc.ConexaoRecusadaEmOCLP", _host, _port) +
                R.T("Mc.NoGXWorksAdicioneNas"), ex);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }

        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    // ===================== Comandos =====================

    /// <summary>Reads <paramref name="words"/> 16-bit words (bytes in PLC order: little-endian).</summary>
    public async Task<byte[]> ReadWordsAsync(McDevice device, int number, int words, CancellationToken ct)
    {
        if (words is < 1 or > MaxWordPoints) throw new ArgumentOutOfRangeException(nameof(words), R.F("Mc.De1APalavrasPor", MaxWordPoints));
        var body = DeviceBlock(device, number, words);
        var data = await TransactAsync(CmdBatchRead, SubWord, body, R.F("Mc.LeituraPalavraS", Name(device, number), words), ct).ConfigureAwait(false);
        if (data.Length < words * 2) throw new InvalidDataException(R.F("Mc.RespostaCurtaEsperavaBytesVieram", words * 2, data.Length));
        return data[..(words * 2)];
    }

    /// <summary>Reads <paramref name="count"/> bit points (2 points per byte: high nibble = first point).</summary>
    public async Task<bool[]> ReadBitsAsync(McDevice device, int number, int count, CancellationToken ct)
    {
        if (count is < 1 or > MaxBitPoints) throw new ArgumentOutOfRangeException(nameof(count), R.F("Mc.De1ABitsPor", MaxBitPoints));
        var body = DeviceBlock(device, number, count);
        var data = await TransactAsync(CmdBatchRead, SubBit, body, R.F("Mc.LeituraBitS", Name(device, number), count), ct).ConfigureAwait(false);
        if (data.Length < (count + 1) / 2) throw new InvalidDataException(R.F("Mc.RespostaCurtaEsperavaBytesVieram", (count + 1) / 2, data.Length));
        var bits = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var b = data[i / 2];
            bits[i] = (i % 2 == 0 ? b >> 4 : b & 0x0F) != 0;
        }
        return bits;
    }

    public Task WriteWordsAsync(McDevice device, int number, byte[] data, CancellationToken ct)
    {
        if (data.Length == 0 || data.Length % 2 != 0) throw new ArgumentException(R.T("Mc.DadosDePalavraPrecisamTer"), nameof(data));
        var words = data.Length / 2;
        var block = DeviceBlock(device, number, words);
        var body = new byte[block.Length + data.Length];
        block.CopyTo(body, 0);
        data.CopyTo(body, block.Length);
        return TransactAsync(CmdBatchWrite, SubWord, body, R.F("Mc.EscritaPalavraS", Name(device, number), words), ct);
    }

    public Task WriteBitsAsync(McDevice device, int number, bool[] values, CancellationToken ct)
    {
        var block = DeviceBlock(device, number, values.Length);
        var body = new byte[block.Length + (values.Length + 1) / 2];
        block.CopyTo(body, 0);
        for (var i = 0; i < values.Length; i++)
            if (values[i]) body[block.Length + i / 2] |= (byte)(i % 2 == 0 ? 0x10 : 0x01);
        var text = values.Length == 1 ? (values[0] ? "ON" : "OFF") : $"{values.Length} bit(s)";
        return TransactAsync(CmdBatchWrite, SubBit, body, R.F("Mc.Escrita", Name(device, number), text), ct);
    }

    /// <summary>Reads the CPU model name (command 0101). Some CPUs/modules do not support it.</summary>
    public async Task<(string Model, ushort Code)> ReadCpuModelAsync(CancellationToken ct)
    {
        var data = await TransactAsync(CmdReadCpuModel, 0x0000, Array.Empty<byte>(), R.T("Mc.LeituraDoModeloDaCPU"), ct).ConfigureAwait(false);
        if (data.Length < 16) throw new InvalidDataException(R.T("Mc.RespostaDoModeloDaCPU"));
        var model = Encoding.ASCII.GetString(data, 0, 16).Trim('\0', ' ');
        var code = data.Length >= 18 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(16)) : (ushort)0;
        return (model, code);
    }

    private string Name(McDevice device, int number) => device.Symbol + McAddress.FormatNumber(device, number, _series);

    /// <summary>Device number (3 bytes) + code (1 byte) + point count (2 bytes).</summary>
    private static byte[] DeviceBlock(McDevice device, int number, int points)
    {
        var block = new byte[6];
        block[0] = (byte)number;
        block[1] = (byte)(number >> 8);
        block[2] = (byte)(number >> 16);
        block[3] = device.Code;
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), (ushort)points);
        return block;
    }

    // ===================== Frame 3E =====================

    /// <summary>Builds the binary 3E request (subheader 50 00).</summary>
    public byte[] BuildRequest(ushort command, ushort subcommand, byte[] body)
    {
        var timer = (ushort)Math.Clamp(_timeoutMs / 250, 1, 0xFFFF);
        var frame = new byte[15 + body.Length];
        frame[0] = 0x50;
        frame[1] = 0x00;
        frame[2] = _network;
        frame[3] = _station;                                        // PC number (0xFF = accessed CPU)
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), 0x03FF); // target module: CPU
        frame[6] = 0x00;                                             // module station (multidrop)
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(7), (ushort)(6 + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(9), timer);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), command);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(13), subcommand);
        body.CopyTo(frame, 15);
        return frame;
    }

    private async Task<byte[]> TransactAsync(ushort command, ushort subcommand, byte[] body, string description, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var stream = _stream ?? throw new IOException(R.T("Mc.NaoConectado"));
            var request = BuildRequest(command, subcommand, body);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeoutMs);
            try
            {
                Frame?.Invoke(FrameDirection.Tx, request, description);
                await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);

                // Reply: D0 00 | network | PC | module (2) | station | length (2) | end code (2) | data
                var header = new byte[9];
                await stream.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
                if (header[0] != 0xD0 || header[1] != 0x00)
                    throw new InvalidDataException(
                        R.F("Mc.RespostaNaoEMC3E", header[0], header[1]) +
                        R.T("Mc.ConfiraSeAPortaEsta"));

                var length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(7));
                if (length < 2 || length > 8192) throw new InvalidDataException(R.F("Mc.ComprimentoInvalidoNaResposta", length));
                var rest = new byte[length];
                await stream.ReadExactlyAsync(rest, cts.Token).ConfigureAwait(false);

                var full = new byte[header.Length + rest.Length];
                header.CopyTo(full, 0);
                rest.CopyTo(full, header.Length);

                var endCode = BinaryPrimitives.ReadUInt16LittleEndian(rest);
                Frame?.Invoke(FrameDirection.Rx, full, endCode == 0
                    ? R.F("Mc.RespostaOKByteSDe", rest.Length - 2)
                    : $"ERRO 0x{endCode:X4} · {McException.Describe(endCode)}");

                if (endCode != 0) throw new McException(endCode, description);
                return rest[2..];
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Close();
                throw new TimeoutException(R.F("Mc.SemRespostaDoCLPEm", _timeoutMs));
            }
            catch (InvalidDataException)
            {
                Close();
                throw;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                Close();
                throw new IOException(R.F("Mc.ConexaoPerdida", ErrorText.Of(ex)), ex);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private void Close()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
    }

    public void Dispose() => Close();
}
