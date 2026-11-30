using FieldProbe.Core;

namespace FieldProbe.Drivers.Mitsubishi;

/// <summary>Explica byte a byte um pacote MC Protocol (SLMP) frame 3E binário: pedido (50 00) ou resposta (D0 00).</summary>
public static class McFrameDecoder
{
    public static DecodedFrame Decode(byte[] data, McSeries series) => FrameDecoding.Run("Mitsubishi MC 3E", data, c =>
    {
        var request = data[0] == 0x50;
        c.Layer(request ? R.T("Mc.MC3ECabecalhoPedido") : R.T("Mc.MC3ECabecalhoResposta"));
        c.Field(2, R.T("Mc.Subcabecalho"), request ? "50 00" : "D0 00", request ? R.T("Mc.PedidoDoFrame3EBinario") : R.T("Mc.RespostaDoFrame3EBinario"));
        c.U8(R.T("Mc.NoDaRede"), v => v.ToString(), R.T("Mc.0APropriaCPUOutro"));
        c.U8("Nº do PC", v => v == 0xFF ? "255 (0xFF)" : v.ToString(), R.T("Mc.0xFFACPUConectada"));
        c.U16LE(R.T("Mc.ModuloDeDestino"), v => FrameCursor.Hex16(v), R.T("Mc.0x03FFCPUDeControle"));
        c.U8(R.T("Mc.EstacaoDoModulo"), note: R.T("Mc.0SemMultidrop"));
        var length = c.U16LE(R.T("Mc.Comprimento"), v => $"{v} bytes", request ? R.T("Mc.DoTimerAteOFim") : R.T("Mc.DoCodigoDeTerminoAte"));
        if (length != c.Remaining) c.Warn(R.F("Mc.OCampoComprimentoDizBytes", length, c.Remaining));

        if (request) DecodeRequest(c, series);
        else DecodeResponse(c);
    });

    private static string CommandName(ushort command) => command switch
    {
        McClient.CmdBatchRead => R.T("Mc.LeituraEmLoteBatchRead"),
        McClient.CmdBatchWrite => R.T("Mc.EscritaEmLoteBatchWrite"),
        McClient.CmdReadCpuModel => R.T("Mc.LeituraDoModeloDaCPU"),
        0x0403 => R.T("Mc.LeituraAleatoriaRandomRead"),
        0x1402 => R.T("Mc.EscritaAleatoriaRandomWrite"),
        0x1001 => "Remote RUN",
        0x1002 => "Remote STOP",
        0x1003 => "Remote PAUSE",
        0x1005 => "Remote latch clear",
        0x1006 => "Remote RESET",
        0x0619 => R.T("Mc.TesteDeLoopback"),
        _ => R.T("Mc.ComandoDesconhecido")
    };

    private static void DecodeRequest(FrameCursor c, McSeries series)
    {
        c.U16LE(R.T("Mc.TimerDeMonitoracao"), v => $"{v} × 250 ms = {v * 0.25:0.##} s", R.T("Mc.QuantoTempoACPUEspera"));

        c.Layer(R.T("Mc.MCComando"));
        var command = c.U16LE(R.T("Mc.Comando"), v => $"{FrameCursor.Hex16(v)} {CommandName(v)}");
        var sub = c.U16LE(R.T("Mc.Subcomando"), v => v switch
        {
            McClient.SubWord => R.T("Mc.0x0000EmPalavrasDe16"),
            McClient.SubBit => R.T("Mc.0x0001EmBits"),
            _ => FrameCursor.Hex16(v)
        });

        if (command is McClient.CmdBatchRead or McClient.CmdBatchWrite)
        {
            c.Layer(R.T("Mc.MCDispositivo"));
            var start = c.Position;
            var number = c.Data[start] | (c.Data[start + 1] << 8) | (c.Data[start + 2] << 16);
            var device = McAddress.FindByCode(c.Data[start + 3]);
            var name = device is null ? R.F("Mc.Dispositivo0x", c.Data[start + 3]) : device.Symbol + McAddress.FormatNumber(device, number, series);
            c.Field(3, R.T("Mc.NoDoDispositivo"), number.ToString(), $"3 bytes little-endian → {name}");
            c.U8(R.T("Mc.CodigoDoDispositivo"), v => device is null ? FrameCursor.Hex8(v) : $"{FrameCursor.Hex8(v)} = {device.Symbol} ({device.Description})");
            var points = c.U16LE(R.T("Mc.QuantidadeDePontos"), v => sub == McClient.SubBit ? $"{v} bit(s)" : R.F("Mc.PalavraS", v));

            var isWrite = command == McClient.CmdBatchWrite;
            c.Frame.Summary = R.F("Mc.Pedido", (isWrite ? R.T("Mc.Escrita2") : R.T("Mc.Leitura")), name, points, (sub == McClient.SubBit ? "bit(s)" : R.T("Mc.PalavraS2")));

            if (isWrite && c.Remaining > 0)
            {
                c.Layer(R.T("Mc.MCDadosEscritos"));
                if (sub == McClient.SubBit) DecodeBits(c, points, name);
                else DecodeWords(c, points, device, number, series);
            }
            return;
        }

        c.Frame.Summary = R.F("Mc.Pedido2", CommandName(command));
    }

    private static void DecodeResponse(FrameCursor c)
    {
        c.Layer(R.T("Mc.MCResultado"));
        var end = c.U16LE(R.T("Mc.CodigoDeTermino"), v => v == 0 ? "0x0000 (OK)" : FrameCursor.Hex16(v), McException.Describe(c.PeekU16LE()));

        if (end != 0)
        {
            c.Warn(R.F("Mc.OCLPRecusouOPedido2", end, McException.Describe(end)));
            c.Frame.Summary = R.F("Mc.RespostaERRO0x", end);
            if (c.Remaining >= 9)
            {
                c.Layer(R.T("Mc.MCInformacaoDoErro"));
                c.U8(R.T("Mc.NoDaRede"));
                c.U8("Nº do PC");
                c.U16LE(R.T("Mc.ModuloDeDestino"), v => FrameCursor.Hex16(v));
                c.U8(R.T("Mc.EstacaoDoModulo"));
                c.U16LE(R.T("Mc.ComandoQueFalhou"), v => $"{FrameCursor.Hex16(v)} {CommandName(v)}");
                c.U16LE(R.T("Mc.Subcomando"), v => FrameCursor.Hex16(v));
            }
            return;
        }

        var size = c.Remaining;
        c.Frame.Summary = size == 0 ? R.T("Mc.RespostaOKEscritaConfirmada") : R.F("Mc.RespostaOKByteSDe2", size);
        if (size == 0) return;

        c.Layer(R.T("Mc.MCDadosLidos"));
        // A resposta não diz o que foi pedido: mostra como palavras (e como texto, se for o modelo da CPU)
        if (size >= 16 && size <= 18 && FrameCursor.Printable(c.Data.AsSpan(c.Position, 16)).Trim('·', ' ').Length >= 3)
        {
            c.Ascii(16, R.T("Mc.ModeloDaCPU"));
            if (c.Remaining >= 2) c.U16LE(R.T("Mc.CodigoDoModelo"), v => FrameCursor.Hex16(v));
            return;
        }
        if (size % 2 != 0 || size > 64)
        {
            c.Rest(R.T("Mc.Dados"), size % 2 != 0 ? R.T("Mc.LeituraEmBitsCadaByte") : R.T("Mc.PalavrasLittleEndian"));
            return;
        }
        var index = 0;
        while (c.Remaining >= 2)
        {
            c.U16LE(R.F("Mc.Palavra", index), v => $"{(short)v} (0x{v:X4})", index == 0 ? R.T("Mc.PalavrasDe16BitsLittle") : string.Empty, 1);
            index++;
        }
    }

    private static void DecodeWords(FrameCursor c, int points, McDevice? device, int number, McSeries series)
    {
        for (var i = 0; i < points && c.Remaining >= 2; i++)
        {
            var label = device is null ? R.F("Mc.Palavra", i) : device.Symbol + McAddress.FormatNumber(device, number + i, series);
            c.U16LE(label, v => $"{(short)v} (0x{v:X4})", i == 0 ? "little-endian" : string.Empty, 1);
        }
    }

    private static void DecodeBits(FrameCursor c, int points, string first)
    {
        for (var i = 0; i < points && c.Remaining >= 1; i += 2)
        {
            var b = c.Data[c.Position];
            var text = $"{((b >> 4) != 0 ? "ON" : "OFF")}" + (i + 1 < points ? $", {((b & 0x0F) != 0 ? "ON" : "OFF")}" : string.Empty);
            c.Field(1, i == 0 ? first : R.F("Mc.Pontos", i, i + 1), text, i == 0 ? R.T("Mc.4BitsAltos1oPonto") : string.Empty, 1);
        }
    }
}
