using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;
using FieldProbe.App.Localization;
using FieldProbe.Drivers.Mitsubishi;
using FieldProbe.Drivers.Omron;
using FieldProbe.Drivers.Siemens;

namespace FieldProbe.App.Services;

/// <summary>Mitsubishi CPU that answered in MC Protocol: model (if reported) and suggested series for the connection.</summary>
public sealed record MelsecProbe(string? Model, string? Series);

/// <summary>Omron PLC that answered in FINS/TCP: model and mode (RUN, MONITOR, PROGRAM), if reported.</summary>
public sealed record FinsProbe(string? Model, string? Mode);

/// <summary>Lightweight protocol identification probes (handshake only, no process data read/write).</summary>
public static class Probes
{
    /// <summary>
    /// Mitsubishi MC Protocol (3E binary): asks for the CPU model (command 0101). Reads and writes no devices.
    /// Null if the port does not speak MC Protocol (another service, ASCII or no answer).
    /// </summary>
    public static async Task<FinsProbe?> FinsAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new FinsClient(ip, port, timeoutMs, udp: false, 0, 0, 0);
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null; // did not complete the FINS/TCP handshake
        }

        string? model = null;
        string? mode = null;
        try
        {
            model = (await client.ReadModelAsync(ct).ConfigureAwait(false)).Model;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // handshake ok: it is FINS, it just did not report the model
        }
        try
        {
            mode = (await client.ReadStatusAsync(ct).ConfigureAwait(false)).ModeText;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // mode unavailable
        }
        return new FinsProbe(string.IsNullOrWhiteSpace(model) ? null : model, mode);
    }

    public static async Task<MelsecProbe?> MelsecAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new McClient(ip, port, timeoutMs, 0, 0xFF, McSeries.QL);
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            var (model, _) = await client.ReadCpuModelAsync(ct).ConfigureAwait(false);
            var series = model.StartsWith("FX5", StringComparison.OrdinalIgnoreCase) ? MitsubishiDrivers.SeriesIqF
                : model.Length > 1 && model[0] is 'R' or 'r' && char.IsDigit(model[1]) ? MitsubishiDrivers.SeriesIqR
                : model.Length > 0 && model[0] is 'Q' or 'L' ? MitsubishiDrivers.SeriesQ
                : null;
            return new MelsecProbe(model.Length > 0 ? model : null, series);
        }
        catch (McException)
        {
            return new MelsecProbe(null, null); // answered in MC Protocol, it just did not report the model
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>OPC UA: sends HEL and waits for ACK (or ERR, which also indicates an OPC UA stack).</summary>
    public static async Task<bool> OpcUaHelloAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var url = Encoding.UTF8.GetBytes($"opc.tcp://{ip}:{port}");
            var message = new byte[32 + url.Length];
            Encoding.ASCII.GetBytes("HELF").CopyTo(message, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), (uint)message.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), 0);       // ProtocolVersion
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(12), 65535);  // ReceiveBufferSize
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(16), 65535);  // SendBufferSize
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(20), 0);      // MaxMessageSize
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(24), 0);      // MaxChunkCount
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(28), url.Length);
            url.CopyTo(message, 32);

            await stream.WriteAsync(message, cts.Token).ConfigureAwait(false);
            var head = new byte[3];
            await stream.ReadExactlyAsync(head, cts.Token).ConfigureAwait(false);
            var type = Encoding.ASCII.GetString(head);
            return type is "ACK" or "ERR";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Siemens S7: tries to connect on the most common slots and, if the CPU accepts, reads the identification
    /// (model, order code, firmware, serial, name) and the operating mode (RUN/STOP).
    /// It is the same read as TIA Portal's "Accessible devices": reads and writes no process data.
    /// </summary>
    public static async Task<string?> S7CotpAsync(string ip, int timeoutMs, CancellationToken ct)
    {
        foreach (var slot in new[] { 1, 2, 0, 3 })
        {
            S7SystemClient client;
            try
            {
                client = await S7SystemClient.ConnectAsync(ip, 102, 0, slot, timeoutMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                continue; // try the next slot
            }

            await using (client)
            {
                string? identity = null;
                string? mode = null;
                try
                {
                    identity = (await client.ReadIdentityAsync(ct).ConfigureAwait(false))?.ToString();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // CPU accepted the connection but did not answer the identification
                }

                try
                {
                    var cpuMode = await client.ReadCpuModeAsync(ct).ConfigureAwait(false);
                    if (cpuMode != S7CpuMode.Unknown) mode = $"CPU em {S7SystemClient.DescribeMode(cpuMode)}";
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // mode unavailable
                }

                var text = identity ?? Loc.T("Scan.S7CpuAccepted");
                return $"{text}{(mode is null ? string.Empty : $" · {mode}")} · rack 0 / slot {slot}";
            }
        }
        return null;
    }

    /// <summary>MQTT: tries an anonymous CONNECT. Returns the CONNACK code (0 = accepted) or null if it is not MQTT.</summary>
    public static async Task<int?> MqttAnonymousAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await tcp.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            var clientId = Encoding.ASCII.GetBytes("fieldprobe-scan");
            var body = new List<byte> { 0x00, 0x04, (byte)'M', (byte)'Q', (byte)'T', (byte)'T', 0x04, 0x02, 0x00, 0x0A, 0x00, (byte)clientId.Length };
            body.AddRange(clientId);
            var packet = new List<byte> { 0x10, (byte)body.Count };
            packet.AddRange(body);

            await stream.WriteAsync(packet.ToArray(), cts.Token).ConfigureAwait(false);
            var ack = new byte[4];
            await stream.ReadExactlyAsync(ack, cts.Token).ConfigureAwait(false);
            if (ack[0] != 0x20) return null;

            try
            {
                await stream.WriteAsync(new byte[] { 0xE0, 0x00 }, cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // ignora
            }
            return ack[3];
        }
        catch
        {
            return null;
        }
    }
}
