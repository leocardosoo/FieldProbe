using FieldProbe.Core;
using FieldProbe.App.Localization;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FieldProbe.App.Services;

/// <summary>Quick network diagnostics: ping and TCP port test.</summary>
public static class NetworkCheck
{
    public static async Task<string> PingAsync(string host, int timeoutMs)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, Math.Max(500, timeoutMs));
            return reply.Status == IPStatus.Success
                ? Loc.F("Net.PingOk", host, reply.RoundtripTime)
                : Loc.F("Net.PingStatus", host, reply.Status);
        }
        catch (Exception ex)
        {
            return Loc.F("Net.PingFailed", host, ErrorText.OfBase(ex));
        }
    }

    public static async Task<(bool Open, string Message)> CheckTcpPortAsync(string host, int port, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        using var tcp = new TcpClient();
        using var cts = new CancellationTokenSource(Math.Max(500, timeoutMs));
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token);
            return (true, Loc.F("Net.PortOpen", host, port, sw.ElapsedMilliseconds));
        }
        catch (OperationCanceledException)
        {
            return (false, Loc.F("Net.PortTimeout", host, port, timeoutMs));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return (false, Loc.F("Net.PortClosed", host, port));
        }
        catch (Exception ex)
        {
            return (false, Loc.F("Net.PortError", host, port, ErrorText.OfBase(ex)));
        }
    }

    /// <summary>Extracts host and port from inputs such as "opc.tcp://10.0.0.5:4840/path" or "10.0.0.5".</summary>
    public static (string Host, int Port) ParseEndpoint(string hostOrUrl, int defaultPort)
    {
        var text = hostOrUrl.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return (uri.Host, uri.Port > 0 ? uri.Port : defaultPort);
        return (text, defaultPort);
    }
}
