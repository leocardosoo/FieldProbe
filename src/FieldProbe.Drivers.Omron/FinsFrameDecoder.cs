using System.Buffers.Binary;
using FieldProbe.Core;

namespace FieldProbe.Drivers.Omron;

/// <summary>Explica byte a byte um pacote Omron FINS: cabeçalho FINS/TCP (se houver), cabeçalho FINS, comando e dados.</summary>
public static class FinsFrameDecoder
{
    public static bool CanDecode(byte[] data) =>
        (data.Length >= 16 && data[0] == (byte)'F' && data[1] == (byte)'I' && data[2] == (byte)'N' && data[3] == (byte)'S') ||
        (data.Length >= 12 && (data[0] & 0xBE) == 0x80);

    public static DecodedFrame Decode(byte[] data) => FrameDecoding.Run("Omron FINS", data, c =>
    {
        if (data[0] == (byte)'F' && data.Length >= 16 && data[1] == (byte)'I')
        {
            c.Layer(R.T("Fins.FINSTCPCabecalho"));
            c.Ascii(4, R.T("Fins.Identificador"), R.T("Fins.SempreFINS"));
            var length = c.U32BE(R.T("Fins.Comprimento"), v => $"{v} bytes", R.T("Fins.DoCampoComandoAteO"));
            var command = c.U32BE(R.T("Fins.Comando"), v => v switch
            {
                0 => R.T("Fins.0PedidoDeNoCliente"),
                1 => R.T("Fins.1NosAtribuidosCLPCliente"),
                2 => R.T("Fins.2QuadroFINS"),
                _ => v.ToString()
            });
            var error = c.U32BE(R.T("Fins.Erro"), v => v == 0 ? "0 (OK)" : $"0x{v:X} · {FinsException.DescribeTcp(v)}");
            if (length != c.Length - 8) c.Warn(R.F("Fins.OCampoComprimentoDizBytes", length, c.Length - 8));
            if (error != 0) c.Warn(R.F("Fins.ErroFINSTCP2", FinsException.DescribeTcp(error)));

            switch (command)
            {
                case 0:
                    c.Layer(R.T("Fins.FINSTCPPedidoDeNo2"));
                    c.U32BE(R.T("Fins.NoDoCliente"), v => v == 0 ? R.T("Fins.0OCLPEscolhe") : v.ToString());
                    c.Frame.Summary = R.T("Fins.HandshakeClientePedeUmNumero");
                    return;
                case 1:
                    c.Layer(R.T("Fins.FINSTCPNosAtribuidos"));
                    var pc = c.U32BE(R.T("Fins.NoDoClientePC"));
                    var plc = c.U32BE(R.T("Fins.NoDoServidorCLP"));
                    c.Frame.Summary = R.F("Fins.HandshakePCNoCLPNo", pc, plc);
                    return;
                case 2:
                    break;
                default:
                    c.Frame.Summary = R.F("Fins.FINSTCPComando", command);
                    return;
            }
        }

        DecodeFins(c);
    });

    private static string CommandName(byte mrc, byte src) => (mrc, src) switch
    {
        (0x01, 0x01) => R.T("Fins.LeituraDeMemoriaMemoryArea"),
        (0x01, 0x02) => R.T("Fins.EscritaDeMemoriaMemoryArea"),
        (0x01, 0x03) => R.T("Fins.PreenchimentoDeMemoriaMemoryArea"),
        (0x01, 0x04) => R.T("Fins.LeituraMultiplaMultipleMemoryArea"),
        (0x01, 0x05) => R.T("Fins.TransferenciaDeMemoria"),
        (0x04, 0x01) => R.T("Fins.RUNMudaOModoDa"),
        (0x04, 0x02) => R.T("Fins.STOPMudaACPUPara"),
        (0x05, 0x01) => R.T("Fins.LeituraDeDadosDaCPU"),
        (0x06, 0x01) => R.T("Fins.LeituraDoEstadoDaCPU"),
        (0x07, 0x01) => R.T("Fins.LeituraDoRelogio"),
        (0x21, 0x01) => R.T("Fins.LimparErro"),
        _ => R.T("Fins.CommandGeneric")
    };

    private static void DecodeFins(FrameCursor c)
    {
        c.Layer(R.T("Fins.FINSCabecalho"));
        var icf = c.U8("ICF", v => (v & 0x40) != 0 ? R.F("Fins.0xResposta", v) : R.F("Fins.0xComando", v, ((v & 0x01) != 0 ? R.T("Fins.SemResposta") : R.T("Fins.PedeResposta"))));
        var isResponse = (icf & 0x40) != 0;
        c.U8("RSV", note: R.T("Fins.Reservado0"));
        c.U8("GCT", note: R.T("Fins.QuantasPontesEntreRedesO"));
        c.U8(R.T("Fins.DNARedeDeDestino"), v => v == 0 ? R.T("Fins.0Local") : v.ToString());
        c.U8(R.T("Fins.DA1NoDeDestino"), note: isResponse ? R.T("Fins.ThePc") : R.T("Fins.ThePlc"));
        c.U8(R.T("Fins.DA2UnidadeDeDestino"), v => v == 0 ? "0 (CPU)" : FrameCursor.Hex8(v));
        c.U8(R.T("Fins.SNARedeDeOrigem"), v => v == 0 ? R.T("Fins.0Local") : v.ToString());
        c.U8(R.T("Fins.SA1NoDeOrigem"), note: isResponse ? R.T("Fins.ThePlc") : R.T("Fins.ThePc"));
        c.U8(R.T("Fins.SA2UnidadeDeOrigem"));
        var sid = c.U8("SID", note: R.T("Fins.NumeroDoPedidoAResposta"));

        c.Layer(isResponse ? R.T("Fins.FINSResposta") : R.T("Fins.FINSComando"));
        var mrc = c.U8("MRC", v => FrameCursor.Hex8(v), R.T("Fins.CodigoPrincipalDoComando"));
        var src = c.U8("SRC", v => $"{FrameCursor.Hex8(v)} · {CommandName(mrc, v)}", R.T("Fins.CodigoSecundario"));
        var name = CommandName(mrc, src);

        if (isResponse)
        {
            var mres = c.Data[c.Position];
            var sres = c.Data.Length > c.Position + 1 ? c.Data[c.Position + 1] : (byte)0;
            var (code, relay, nonFatal, fatal) = FinsException.Split(mres, sres);
            c.Field(2, R.T("Fins.CodigoDeTermino"), code == 0 ? "0x0000 (OK)" : $"0x{code:X4}", FinsException.Describe(code) +
                (relay ? R.T("Fins.ErroDeRepasseNaRede") : string.Empty) + (fatal ? R.T("Fins.CPUComERROFATAL") : nonFatal ? R.T("Fins.CPUComErroNaoFatal") : string.Empty));
            if (code != 0) c.Warn(R.F("Fins.OCLPRecusouOPedido2", code, FinsException.Describe(code)));
            if (fatal) c.Warn(R.T("Fins.ACPUEstaComErro"));
            else if (nonFatal) c.Warn(R.T("Fins.ACPUEstaComErro2"));
            c.Frame.Summary = code != 0 ? R.F("Fins.RespostaERRO0x", name, code) : R.F("Fins.RespostaOKSID", name, sid);
            if (code != 0 || c.Remaining == 0) return;

            c.Layer(R.T("Fins.FINSDados"));
            if (mrc == 0x05 && src == 0x01 && c.Remaining >= 20)
            {
                c.Ascii(20, R.T("Fins.ModeloDaCPU"));
                if (c.Remaining >= 20) c.Ascii(20, R.T("Fins.Versao"));
                c.Rest(R.T("Fins.OutrosDadosDaCPU"));
                return;
            }
            if (mrc == 0x06 && src == 0x01 && c.Remaining >= 2)
            {
                c.U8(R.T("Fins.Estado"), v => v switch { 0x00 => R.T("Fins.0x00Parada"), 0x01 => R.T("Fins.0x01Rodando"), 0x80 => R.T("Fins.0x80CPUEmEspera"), _ => FrameCursor.Hex8(v) });
                c.U8(R.T("Fins.Modo"), v => v switch { 0x00 => "0x00 (PROGRAM)", 0x02 => "0x02 (MONITOR)", 0x04 => "0x04 (RUN)", _ => FrameCursor.Hex8(v) });
                if (c.Remaining >= 2) c.U16BE(R.T("Fins.ErrosFatais"), v => v == 0 ? "nenhum" : FrameCursor.Hex16(v));
                if (c.Remaining >= 2) c.U16BE(R.T("Fins.ErrosNaoFatais"), v => v == 0 ? "nenhum" : FrameCursor.Hex16(v));
                if (c.Remaining >= 4) c.Bytes(4, R.T("Fins.MensagensFAL"));
                if (c.Remaining >= 16) c.Ascii(16, R.T("Fins.MensagemDeErro"));
                return;
            }
            if (c.Remaining % 2 != 0 || c.Remaining > 64)
            {
                c.Rest(R.T("Fins.Dados"), c.Remaining % 2 != 0 ? R.T("Fins.LeituraDeBits1Byte") : R.T("Fins.PalavrasBigEndian"));
                return;
            }
            var index = 0;
            while (c.Remaining >= 2)
            {
                c.U16BE(R.F("Fins.Palavra", index), v => $"{(short)v} (0x{v:X4})", index == 0 ? R.T("Fins.BigEndian32BitsPalavra") : string.Empty, 1);
                index++;
            }
            return;
        }

        c.Frame.Summary = R.F("Fins.ComandoSID", name, sid);
        if (mrc != 0x01 || src is not (0x01 or 0x02) || c.Remaining < 6) return;

        c.Layer(R.T("Fins.FINSAreaDeMemoria"));
        var areaCode = c.Data[c.Position];
        var wire = BinaryPrimitives.ReadUInt16BigEndian(c.Data.AsSpan(c.Position + 1));
        var area = FinsAddress.FindByCode(areaCode, wire, out var isBit);
        c.U8(R.T("Fins.CodigoDaArea"), v => area is null ? FrameCursor.Hex8(v) : $"{FrameCursor.Hex8(v)} = {area.Description} ({(isBit ? "bits" : R.T("Fins.Palavras"))})");
        var word = c.U16BE(R.T("Fins.Endereco"), v => area is null ? v.ToString() : $"{v} → {area.Prefix}{v - area.AddressOffset}");
        var bit = c.U8("Bit", v => isBit ? v.ToString("00") : R.F("Fins.AcessoEmPalavras", v));
        var count = c.U16BE(R.T("Fins.Quantidade"), v => isBit ? $"{v} bit(s)" : R.F("Fins.WordCount", v));
        var label = area is null ? R.F("Fins.Area0x", areaCode, word) : $"{(area.Prefix == "CIO" ? string.Empty : area.Prefix)}{word - area.AddressOffset}{(isBit ? $".{bit:00}" : string.Empty)}";
        c.Frame.Summary = R.F("Fins.ComandoSID2", (src == 0x02 ? R.T("Fins.Escrita2") : R.T("Fins.Leitura2")), label, count, (isBit ? "bit(s)" : R.T("Fins.PalavraS2")), sid);

        if (src != 0x02 || c.Remaining == 0) return;
        c.Layer(R.T("Fins.FINSDadosEscritos"));
        if (isBit)
        {
            for (var i = 0; i < count && c.Remaining >= 1; i++)
                c.U8($"Bit {i}", v => v != 0 ? "ON" : "OFF", level: 1);
            return;
        }
        for (var i = 0; i < count && c.Remaining >= 2; i++)
            c.U16BE(area is null ? R.F("Fins.Palavra", i) : $"{(area.Prefix == "CIO" ? string.Empty : area.Prefix)}{word - area.AddressOffset + i}",
                v => $"{(short)v} (0x{v:X4})", i == 0 ? "big-endian" : string.Empty, 1);
    }
}
