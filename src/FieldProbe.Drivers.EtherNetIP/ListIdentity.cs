using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.EtherNetIP;

/// <summary>Identidade de um device EtherNet/IP (resposta ao comando ListIdentity 0x63).</summary>
public sealed record EipIdentity(
    ushort VendorId,
    ushort DeviceType,
    ushort ProductCode,
    byte RevisionMajor,
    byte RevisionMinor,
    ushort Status,
    uint SerialNumber,
    string ProductName,
    byte State)
{
    public string VendorName => VendorId switch
    {
        1 => "Rockwell Automation / Allen-Bradley",
        47 => "Omron",
        _ => $"Vendor {VendorId}"
    };

    /// <summary>Atributo State do objeto Identity.</summary>
    public string StateText => State switch
    {
        0 => R.T("Eip.State.Nonexistent"),
        1 => R.T("Eip.EmAutoteste"),
        2 => R.T("Eip.EmEsperaStandby"),
        3 => R.T("Eip.State.Operational"),
        4 => R.T("Eip.FalhaGraveRecuperavel"),
        5 => R.T("Eip.FalhaGraveNaoRecuperavel"),
        255 => R.T("Eip.PadraoNaoInformado"),
        _ => R.F("Eip.Codigo", State)
    };

    /// <summary>Palavra de Status do objeto Identity, bit a bit (ODVA, Volume 1, objeto Identity).</summary>
    public string StatusText
    {
        get
        {
            var parts = new List<string>
            {
                ((Status >> 4) & 0x0F) switch
                {
                    0x0 => R.T("Eip.AutotesteOuStatusIndefinido"),
                    0x1 => R.T("Eip.AtualizacaoDeFirmwareEmAndamento"),
                    0x2 => R.T("Eip.PeloMenosUmaConexaoDe"),
                    0x3 => R.T("Eip.NenhumaConexaoDeIO"),
                    0x4 => R.T("Eip.ConfiguracaoNaoVolatilCorrompida"),
                    0x5 => R.T("Eip.FalhaGrave"),
                    0x6 => R.T("Eip.PeloMenosUmaConexaoDe2"),
                    0x7 => R.T("Eip.ConexoesDeIOEstabelecidas"),
                    var x => R.F("Eip.StatusEstendido0x", x)
                }
            };
            if ((Status & 0x0001) != 0) parts.Add(R.T("Eip.ComDonoOwned"));
            if ((Status & 0x0004) != 0) parts.Add("configurado");
            if ((Status & 0x0100) != 0) parts.Add(R.T("Eip.FALHALEVERecuperavel"));
            if ((Status & 0x0200) != 0) parts.Add(R.T("Eip.FALHALEVENaoRecuperavel"));
            if ((Status & 0x0400) != 0) parts.Add(R.T("Eip.MajorFaultRecoverableUpper"));
            if ((Status & 0x0800) != 0) parts.Add(R.T("Eip.MajorFaultUnrecoverableUpper"));
            return string.Join(" · ", parts);
        }
    }

    public DiagnosticSeverity StatusSeverity =>
        State is 4 or 5 || (Status & 0x0C00) != 0 ? DiagnosticSeverity.Critical
        : (Status & 0x0300) != 0 || ((Status >> 4) & 0x0F) is 0x2 or 0x4 or 0x5 ? DiagnosticSeverity.Warning
        : State == 3 ? DiagnosticSeverity.Ok
        : DiagnosticSeverity.Info;

    public string DeviceTypeName => DeviceType switch
    {
        0x00 => "Generic Device",
        0x02 => "AC Drive",
        0x0C => "Communications Adapter",
        0x0E => "Programmable Logic Controller",
        0x18 => "Human-Machine Interface",
        0x2B => "Generic Device (keyable)",
        _ => R.F("Eip.Tipo0x", DeviceType)
    };
}

/// <summary>Implementação direta do ListIdentity (encapsulamento EtherNet/IP, TCP 44818).</summary>
public static class ListIdentity
{
    public static async Task<EipIdentity> QueryAsync(
        string host, int port, int timeoutMs, Action<FrameDirection, byte[], string>? log, CancellationToken ct)
    {
        using var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Max(1000, timeoutMs));

        try
        {
            await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            var stream = tcp.GetStream();

            // Cabeçalho de encapsulamento (24 bytes, little-endian): comando 0x0063, demais campos zerados.
            var request = new byte[24];
            BinaryPrimitives.WriteUInt16LittleEndian(request, 0x0063);
            log?.Invoke(FrameDirection.Tx, request, "EtherNet/IP ListIdentity (0x63)");
            await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);

            var header = new byte[24];
            await stream.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
            var status = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            var data = new byte[length];
            await stream.ReadExactlyAsync(data, cts.Token).ConfigureAwait(false);
            log?.Invoke(FrameDirection.Rx, header.Concat(data).ToArray(), R.F("Eip.ListIdentityRespostaBytesStatus", length, status));

            if (status != 0) throw new InvalidDataException(R.F("Eip.ODeviceRetornouStatusDe", status));
            return Parse(data);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(R.F("Eip.SemRespostaDeEmMs", host, port, timeoutMs));
        }
    }

    /// <summary>Interpreta o item CIP Identity (tipo 0x0C) da resposta.</summary>
    public static EipIdentity Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) throw new InvalidDataException(R.T("Eip.RespostaListIdentityVazia"));
        var itemCount = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (itemCount == 0) throw new InvalidDataException(R.T("Eip.RespostaListIdentitySemItens"));

        var pos = 2;
        var itemType = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
        var itemLength = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
        pos += 4;
        if (itemType != 0x000C || data.Length < pos + itemLength) throw new InvalidDataException(R.F("Eip.ItemInesperado0x", itemType));

        // Versão do protocolo (2) + sockaddr (16, big-endian) = 18 bytes antes da identidade.
        pos += 18;
        var vendor = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
        var deviceType = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
        var productCode = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 4)..]);
        var major = data[pos + 6];
        var minor = data[pos + 7];
        var status = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 8)..]);
        var serial = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 10)..]);
        var nameLength = data[pos + 14];
        var name = Encoding.ASCII.GetString(data.Slice(pos + 15, nameLength));
        var stateIndex = pos + 15 + nameLength;
        var state = stateIndex < data.Length ? data[stateIndex] : (byte)0xFF;

        return new EipIdentity(vendor, deviceType, productCode, major, minor, status, serial, name, state);
    }
}
