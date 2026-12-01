using FieldProbe.App.Localization;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using FieldProbe.Core;
using FieldProbe.Drivers.EtherNetIP;
using FieldProbe.Drivers.Mitsubishi;
using FieldProbe.Drivers.Modbus;
using FieldProbe.Drivers.Mqtt;
using FieldProbe.Drivers.Omron;
using FieldProbe.Drivers.OpcUa;
using FieldProbe.Drivers.Siemens;

namespace FieldProbe.App.Services;

public sealed record PortDefinition(int Port, string Name, bool Industrial);

/// <summary>Security finding for an asset.</summary>
public sealed record ScanFinding(DiagnosticSeverity Severity, string Category, string Message, string Recommendation)
{
    public string SeverityText => Severity switch
    {
        DiagnosticSeverity.Critical => Loc.T("Sev.Critical"),
        DiagnosticSeverity.Warning => Loc.T("Sev.Warning"),
        DiagnosticSeverity.Ok => "OK",
        _ => "Info"
    };
}

/// <summary>An asset found by the scan.</summary>
public sealed class ScanResult
{
    public required string Ip { get; init; }
    public string Hostname { get; set; } = string.Empty;
    public string Mac { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public List<int> OpenPorts { get; } = new();
    public List<string> Protocols { get; } = new();
    public List<string> Identity { get; } = new();
    public List<ScanFinding> Findings { get; } = new();
    public string? SuggestedProtocol { get; set; }
    public int SuggestedPort { get; set; }

    /// <summary>Options already discovered for the suggested connection (e.g. Mitsubishi CPU series).</summary>
    public Dictionary<string, string> SuggestedOptions { get; } = new();

    public string PortsText => string.Join(", ", OpenPorts.OrderBy(p => p));
    public string ProtocolsText => string.Join(", ", Protocols.Distinct());
    public string IdentityText
    {
        get
        {
            var parts = new List<string>();
            if (Vendor.Length > 0 && !Identity.Any(i => i.Contains(Vendor, StringComparison.OrdinalIgnoreCase)))
                parts.Add(Vendor);
            parts.AddRange(Identity);
            return parts.Count == 0 ? "-" : string.Join(" · ", parts);
        }
    }

    public DiagnosticSeverity WorstSeverity => Findings.Count == 0 ? DiagnosticSeverity.Info : Findings.Max(f => f.Severity);

    public string SeverityText => WorstSeverity switch
    {
        DiagnosticSeverity.Critical => Loc.T("Sev.Critical"),
        DiagnosticSeverity.Warning => Loc.T("Sev.Warning"),
        _ => "OK"
    };

    public string FindingsText
    {
        get
        {
            var critical = Findings.Count(f => f.Severity == DiagnosticSeverity.Critical);
            var warning = Findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
            return critical + warning == 0 ? Loc.T("Sev.NoRisk") : Loc.F("Sev.Summary", critical, warning);
        }
    }

    /// <summary>Short name for creating a connection (identified product or IP).</summary>
    public string ShortName
    {
        get
        {
            var name = Identity.FirstOrDefault()?.Split('(')[0].Trim();
            return string.IsNullOrWhiteSpace(name) || (name.StartsWith("porta", StringComparison.OrdinalIgnoreCase) || name.StartsWith("port ", StringComparison.OrdinalIgnoreCase)) ? Ip : $"{name} {Ip}";
        }
    }
}

public sealed record ScanProgress(int Done, int Total, int Found, string Current);

/// <summary>
/// Active scan of an IP range (TCP connect) with industrial protocol identification
/// and security findings. Does not exploit vulnerabilities: it only connects and identifies.
/// </summary>
public sealed class NetworkScanner
{
    public static readonly IReadOnlyList<PortDefinition> KnownPorts = new PortDefinition[]
    {
        new(502, "Modbus TCP", true),
        new(102, "Siemens S7", true),
        new(44818, "EtherNet/IP", true),
        new(4840, "OPC UA", true),
        new(1883, "MQTT", true),
        new(8883, "MQTT TLS", true),
        new(20000, "DNP3", true),
        new(2404, "IEC 60870-5-104", true),
        new(9600, "Omron FINS", true),
        new(5000, "Mitsubishi MC/SLMP", true),
        new(5001, "Mitsubishi MC/SLMP", true),
        new(5007, "Mitsubishi GX Works (MELSOFT)", true),
        new(80, "HTTP", false),
        new(443, "HTTPS", false),
        new(21, "FTP", false),
        new(22, "SSH", false),
        new(23, "Telnet", false),
        new(445, "SMB", false),
        new(3389, "RDP", false),
        new(5900, "VNC", false)
    };

    /// <summary>Protocol name in the result list when the probe confirms MC Protocol (followed by the port).</summary>
    private const string McProtocolName = "Mitsubishi MC/SLMP";

    /// <summary>Protocol name when the probe confirms FINS/TCP.</summary>
    private const string FinsProtocolName = "Omron FINS/TCP";

    /// <summary>Maximum number of TCP connections open at the same time (avoids overloading the PC and the OT network).</summary>
    private const int MaxConcurrentSockets = 200;

    private SemaphoreSlim _sockets = new(MaxConcurrentSockets, MaxConcurrentSockets);

    public async Task ScanAsync(
        IReadOnlyList<IPAddress> hosts,
        IReadOnlyList<int> ports,
        int timeoutMs,
        int parallelism,
        IProgress<ScanProgress>? progress,
        Action<ScanResult> onFound,
        CancellationToken ct)
    {
        var done = 0;
        var found = 0;
        _sockets = new SemaphoreSlim(MaxConcurrentSockets, MaxConcurrentSockets);
        using var gate = new SemaphoreSlim(Math.Clamp(parallelism, 1, 256));

        var tasks = hosts.Select(async host =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var result = await ScanHostAsync(host, ports, timeoutMs, ct).ConfigureAwait(false);
                if (result is not null)
                {
                    Interlocked.Increment(ref found);
                    onFound(result);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // host with an unexpected error: the scan goes on
            }
            finally
            {
                gate.Release();
                var current = Interlocked.Increment(ref done);
                progress?.Report(new ScanProgress(current, hosts.Count, Volatile.Read(ref found), host.ToString()));
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // interrupted by the user
        }
    }

    private async Task<ScanResult?> ScanHostAsync(IPAddress host, IReadOnlyList<int> ports, int timeoutMs, CancellationToken ct)
    {
        var ip = host.ToString();
        var checks = await Task.WhenAll(ports.Select(async port => (Port: port, Open: await IsOpenAsync(ip, port, timeoutMs, ct).ConfigureAwait(false)))).ConfigureAwait(false);
        var open = checks.Where(c => c.Open).Select(c => c.Port).ToList();
        if (open.Count == 0) return null;

        var result = new ScanResult { Ip = ip };
        result.OpenPorts.AddRange(open);
        result.Mac = await Task.Run(() => ArpLookup(host), ct).ConfigureAwait(false);
        result.Vendor = MacVendors.Lookup(result.Mac) ?? string.Empty;
        result.Hostname = await ReverseDnsAsync(host, ct).ConfigureAwait(false);

        var probeTimeout = Math.Max(1500, timeoutMs * 4);
        foreach (var port in open.OrderBy(p => p))
            await IdentifyAsync(result, port, probeTimeout, ct).ConfigureAwait(false);

        // Suggested protocol for "Create connection" (the richest first).
        (int Port, string Protocol)[] preference =
        {
            (4840, OpcUaDriver.Protocol),
            (44818, EtherNetIpDriver.Protocol),
            (102, S7Driver.Protocol),
            (502, ModbusDrivers.TcpName),
            (1883, MqttDriver.Protocol),
            (9600, OmronDriver.Protocol),
            (5000, MitsubishiDriver.Protocol),
            (5001, MitsubishiDriver.Protocol)
        };
        foreach (var (port, protocol) in preference)
        {
            if (!open.Contains(port)) continue;
            // Port 5000/5001 only becomes a Mitsubishi connection if the probe confirmed MC Protocol (other services use these ports)
            if (protocol == MitsubishiDriver.Protocol && !result.Protocols.Contains($"{McProtocolName} ({port})")) continue;
            if (protocol == OmronDriver.Protocol && !result.Protocols.Contains(FinsProtocolName)) continue;
            result.SuggestedPort = port;
            result.SuggestedProtocol = protocol;
            break;
        }

        return result;
    }

    private static async Task IdentifyAsync(ScanResult r, int port, int timeoutMs, CancellationToken ct)
    {
        var ip = r.Ip;
        switch (port)
        {
            case 502:
                r.Protocols.Add("Modbus TCP");
                try
                {
                    using var transport = new ModbusTcpTransport(ip, 502, timeoutMs);
                    await transport.ConnectAsync(ct).ConfigureAwait(false);
                    var id = await new ModbusClient(transport).ReadDeviceIdentificationAsync(1, ct).ConfigureAwait(false);
                    if (id.Count > 0) r.Identity.Add(string.Join(" ", id.Select(x => x.Value)));
                }
                catch
                {
                    // FC 43 is optional in Modbus: many devices do not answer it
                }
                r.Findings.Add(new(DiagnosticSeverity.Warning, "Modbus TCP",
                    Loc.T("Find.Modbus"),
                    Loc.T("Find.Modbus.Rec")));
                break;

            case 44818:
                r.Protocols.Add("EtherNet/IP");
                try
                {
                    var id = await ListIdentity.QueryAsync(ip, 44818, timeoutMs, null, ct).ConfigureAwait(false);
                    r.Identity.Add($"{id.ProductName} ({id.VendorName}, fw {id.RevisionMajor}.{id.RevisionMinor:D3}, S/N {id.SerialNumber:X8})");
                }
                catch
                {
                    // continue without identification
                }
                r.Findings.Add(new(DiagnosticSeverity.Warning, "EtherNet/IP",
                    Loc.T("Find.Eip"),
                    Loc.T("Find.Eip.Rec")));
                break;

            case 102:
                r.Protocols.Add("Siemens S7 (ISO-TSAP)");
                var s7 = await Probes.S7CotpAsync(ip, timeoutMs, ct).ConfigureAwait(false);
                r.Identity.Add(s7 ?? Loc.T("Scan.S7NoRackSlot"));
                if (s7?.Contains("CPU em STOP", StringComparison.Ordinal) == true)
                    r.Findings.Add(new(DiagnosticSeverity.Warning, "Siemens S7",
                        Loc.T("Find.S7Stop"),
                        Loc.T("Find.S7Stop.Rec")));
                r.Findings.Add(new(DiagnosticSeverity.Warning, "Siemens S7",
                    Loc.T("Find.S7"),
                    Loc.T("Find.S7.Rec")));
                break;

            case 4840:
                var isUa = await Probes.OpcUaHelloAsync(ip, 4840, timeoutMs, ct).ConfigureAwait(false);
                r.Protocols.Add(isUa ? "OPC UA" : Loc.T("Scan.Port4840NoUa"));
                if (!isUa) break;

                var ua = await OpcUaDiscovery.GetServerInfoAsync(ip, 4840, timeoutMs, ct).ConfigureAwait(false);
                if (ua is null)
                {
                    r.Findings.Add(new(DiagnosticSeverity.Info, "OPC UA",
                        Loc.T("Find.UaFound"),
                        Loc.T("Find.UaFound.Rec")));
                    break;
                }

                var uaName = !string.IsNullOrWhiteSpace(ua.ApplicationName) ? ua.ApplicationName : ua.ProductUri;
                if (!string.IsNullOrWhiteSpace(uaName)) r.Identity.Add($"OPC UA: {uaName}");

                r.Findings.Add(new(DiagnosticSeverity.Info, "OPC UA",
                    Loc.F("Find.UaPolicies", uaName ?? "-", string.Join(", ", ua.Policies)),
                    Loc.T("Find.UaPolicies.Rec")));
                if (ua.AllowsNoSecurity)
                    r.Findings.Add(new(DiagnosticSeverity.Warning, "OPC UA",
                        Loc.T("Find.UaNone"),
                        Loc.T("Find.UaNone.Rec")));
                if (ua.AllowsAnonymous)
                    r.Findings.Add(new(DiagnosticSeverity.Warning, "OPC UA",
                        Loc.T("Find.UaAnon"),
                        Loc.T("Find.UaAnon.Rec")));
                break;

            case 1883:
                var code = await Probes.MqttAnonymousAsync(ip, 1883, timeoutMs, ct).ConfigureAwait(false);
                r.Protocols.Add(code is null ? Loc.T("Scan.Port1883NoMqtt") : "MQTT");
                if (code == 0)
                    r.Findings.Add(new(DiagnosticSeverity.Critical, "MQTT",
                        Loc.T("Find.MqttAnon"),
                        Loc.T("Find.MqttAnon.Rec")));
                else if (code is 4 or 5)
                    r.Findings.Add(new(DiagnosticSeverity.Warning, "MQTT",
                        Loc.T("Find.MqttNoTls"),
                        Loc.T("Find.MqttNoTls.Rec")));
                break;

            case 8883:
                r.Protocols.Add("MQTT TLS");
                r.Findings.Add(new(DiagnosticSeverity.Ok, "MQTT", Loc.T("Find.MqttTls"), string.Empty));
                break;

            case 20000:
                r.Protocols.Add("DNP3");
                r.Findings.Add(new(DiagnosticSeverity.Warning, "DNP3",
                    Loc.T("Find.Dnp3"),
                    Loc.T("Find.Dnp3.Rec")));
                break;

            case 2404:
                r.Protocols.Add("IEC 60870-5-104");
                r.Findings.Add(new(DiagnosticSeverity.Warning, "IEC 104",
                    Loc.T("Find.Iec104"),
                    Loc.T("Find.Iec104.Rec")));
                break;

            case 9600:
                // FINS/TCP handshake + CPU model (05 01): reads and writes no memory
                var fins = await Probes.FinsAsync(ip, 9600, timeoutMs, ct).ConfigureAwait(false);
                if (fins is null)
                {
                    r.Protocols.Add(Loc.T("Scan.Port9600NoFins"));
                    r.Findings.Add(new(DiagnosticSeverity.Info, "Omron FINS",
                        Loc.T("Find.FinsNoTcp"),
                        Loc.T("Find.FinsNoTcp.Rec")));
                    break;
                }
                r.Protocols.Add(FinsProtocolName);
                r.Identity.Add(fins.Model is null ? "Omron · FINS/TCP" : $"Omron {fins.Model}");
                if (fins.Mode is { } finsMode && finsMode != "RUN")
                    r.Findings.Add(new(DiagnosticSeverity.Warning, "Omron FINS",
                        Loc.F("Find.FinsMode", finsMode, Loc.T(finsMode == "PROGRAM" ? "Find.FinsMode.Program" : "Find.FinsMode.Monitor")),
                        Loc.T("Find.FinsMode.Rec")));
                r.Findings.Add(new(DiagnosticSeverity.Warning, "Omron FINS",
                    Loc.T("Find.Fins"),
                    Loc.T("Find.Fins.Rec")));
                break;

            case 5000:
            case 5001:
                // Common ports for MC Protocol/SLMP, but also used by other services: only counts if the CPU answers
                var melsec = await Probes.MelsecAsync(ip, port, timeoutMs, ct).ConfigureAwait(false);
                if (melsec is null)
                {
                    r.Protocols.Add(Loc.F("Scan.PortNotMc", port));
                    break;
                }
                r.Protocols.Add($"{McProtocolName} ({port})");
                r.Identity.Add(melsec.Model is null ? Loc.F("Scan.MelsecOnPort", port) : $"Mitsubishi {melsec.Model}");
                if (melsec.Series is { } series) r.SuggestedOptions["Series"] = series;
                r.Findings.Add(new(DiagnosticSeverity.Warning, "Mitsubishi MC",
                    Loc.F("Find.Mc", port),
                    Loc.T("Find.Mc.Rec")));
                break;

            case 5007:
                r.Protocols.Add("Mitsubishi GX Works (MELSOFT)");
                r.Findings.Add(new(DiagnosticSeverity.Warning, "Mitsubishi",
                    Loc.T("Find.GxWorks"),
                    Loc.T("Find.GxWorks.Rec")));
                break;

            case 23:
                r.Protocols.Add("Telnet");
                r.Findings.Add(new(DiagnosticSeverity.Critical, "Telnet",
                    Loc.T("Find.Telnet"),
                    Loc.T("Find.Telnet.Rec")));
                break;

            case 21:
                r.Protocols.Add("FTP");
                r.Findings.Add(new(DiagnosticSeverity.Warning, "FTP",
                    Loc.T("Find.Ftp"),
                    Loc.T("Find.Ftp.Rec")));
                break;

            case 80:
                r.Protocols.Add("HTTP");
                r.Findings.Add(new(DiagnosticSeverity.Warning, Loc.T("Cat.WebUi"),
                    Loc.T("Find.Http"),
                    Loc.T("Find.Http.Rec")));
                break;

            case 443:
                r.Protocols.Add("HTTPS");
                r.Findings.Add(new(DiagnosticSeverity.Info, Loc.T("Cat.WebUi"), Loc.T("Find.Https"), Loc.T("Find.Https.Rec")));
                break;

            case 22:
                r.Protocols.Add("SSH");
                r.Findings.Add(new(DiagnosticSeverity.Info, "SSH", Loc.T("Find.Ssh"), Loc.T("Find.Ssh.Rec")));
                break;

            case 445:
                r.Protocols.Add("SMB");
                r.Findings.Add(new(DiagnosticSeverity.Warning, "SMB",
                    Loc.T("Find.Smb"),
                    Loc.T("Find.Smb.Rec")));
                break;

            case 3389:
                r.Protocols.Add("RDP");
                r.Findings.Add(new(DiagnosticSeverity.Warning, Loc.T("Cat.RemoteAccess"),
                    Loc.T("Find.Rdp"),
                    Loc.T("Find.Rdp.Rec")));
                break;

            case 5900:
                r.Protocols.Add("VNC");
                r.Findings.Add(new(DiagnosticSeverity.Warning, Loc.T("Cat.RemoteAccess"),
                    Loc.T("Find.Vnc"),
                    Loc.T("Find.Vnc.Rec")));
                break;

            default:
                r.Protocols.Add(Loc.F("Scan.PortLabel", port));
                break;
        }
    }

    private async Task<bool> IsOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        await _sockets.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(50, timeoutMs));
            try
            {
                await tcp.ConnectAsync(IPAddress.Parse(ip), port, cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch (SocketException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
        finally
        {
            _sockets.Release();
        }
    }

    private static async Task<string> ReverseDnsAsync(IPAddress host, CancellationToken ct)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(host).WaitAsync(TimeSpan.FromMilliseconds(800), ct).ConfigureAwait(false);
            return entry.HostName == host.ToString() ? string.Empty : entry.HostName;
        }
        catch
        {
            return string.Empty;
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddress, ref uint physicalAddressLength);

    /// <summary>MAC via ARP (only works for hosts on the same subnet).</summary>
    private static string ArpLookup(IPAddress host)
    {
        try
        {
            // The Windows API requires a buffer of at least 8 bytes (2 ULONGs), even for a 6-byte MAC.
            var mac = new byte[8];
            uint length = 8;
            var destination = BitConverter.ToUInt32(host.GetAddressBytes(), 0);
            if (SendARP(destination, 0, mac, ref length) == 0 && length >= 6)
                return string.Join(":", mac.Take((int)length).Select(b => b.ToString("X2")));
        }
        catch
        {
            // outside Windows or without permission
        }
        return string.Empty;
    }
}

/// <summary>Parses IP ranges: 192.168.1.0/24, 192.168.1.10-50, 10.0.0.1-10.0.0.20, comma-separated IPs.</summary>
public static class IpRangeParser
{
    public const int MaxHosts = 4096;

    public static List<IPAddress> Parse(string text)
    {
        var result = new List<uint>();
        foreach (var part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Contains('/'))
            {
                var slash = part.IndexOf('/');
                var baseIp = ToUInt(IPAddress.Parse(part[..slash]));
                var prefix = int.Parse(part[(slash + 1)..]);
                if (prefix is < 20 or > 32) throw new FormatException(Loc.T("Range.Mask"));

                var mask = prefix == 32 ? uint.MaxValue : ~((1u << (32 - prefix)) - 1);
                var network = baseIp & mask;
                var count = 1u << (32 - prefix);
                if (prefix >= 31)
                {
                    for (uint i = 0; i < count; i++) result.Add(network + i);
                }
                else
                {
                    for (uint i = 1; i < count - 1; i++) result.Add(network + i); // without network and broadcast
                }
            }
            else if (part.Contains('-'))
            {
                var dash = part.IndexOf('-');
                var start = IPAddress.Parse(part[..dash]);
                var endText = part[(dash + 1)..];
                IPAddress end;
                if (endText.Contains('.'))
                {
                    end = IPAddress.Parse(endText);
                }
                else
                {
                    var bytes = start.GetAddressBytes();
                    bytes[3] = byte.Parse(endText);
                    end = new IPAddress(bytes);
                }

                var a = ToUInt(start);
                var b = ToUInt(end);
                if (b < a) (a, b) = (b, a);
                if (b - a >= MaxHosts) throw new FormatException(Loc.F("Range.TooLarge", MaxHosts));
                for (var i = a; i <= b; i++) result.Add(i);
            }
            else
            {
                result.Add(ToUInt(IPAddress.Parse(part)));
            }

            if (result.Count > MaxHosts) throw new FormatException(Loc.F("Range.TooLarge", MaxHosts));
        }

        return result.Distinct().Select(FromUInt).ToList();
    }

    /// <summary>Suggests the subnet of the active network adapter (limited to /24).</summary>
    public static string SuggestLocalRange()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var prefix = Math.Max(24, address.PrefixLength);
                    var mask = ~((1u << (32 - prefix)) - 1);
                    var network = FromUInt(ToUInt(address.Address) & mask);
                    return $"{network}/{prefix}";
                }
            }
        }
        catch
        {
            // no access to the interfaces
        }
        return "192.168.0.0/24";
    }

    private static uint ToUInt(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4) throw new FormatException(Loc.T("Range.Ipv4Only"));
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static IPAddress FromUInt(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return new IPAddress(bytes);
    }
}
