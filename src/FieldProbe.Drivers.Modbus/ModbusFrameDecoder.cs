using FieldProbe.Core;

namespace FieldProbe.Drivers.Modbus;

/// <summary>Explains a Modbus TCP (MBAP + PDU) or RTU (unit + PDU + CRC) packet byte by byte.</summary>
public static class ModbusFrameDecoder
{
    public static DecodedFrame Decode(byte[] data, FrameDirection direction, bool rtu)
    {
        var request = direction == FrameDirection.Tx;
        return FrameDecoding.Run(rtu ? "Modbus RTU" : "Modbus TCP", data, c =>
        {
            byte unit;
            var pduEnd = c.Length;
            if (rtu)
            {
                c.Layer(R.T("Modbus.ModbusRTUEndereco"));
                unit = c.U8(R.T("Modbus.EnderecoDoEscravoUnitID"), note: R.T("Modbus2.QualEquipamentoDoBarramentoRS"));
                pduEnd = c.Length - 2; // the last 2 bytes are the CRC
            }
            else
            {
                c.Layer(R.T("Modbus.ModbusTCPCabecalhoMBAP"));
                c.U16BE("Transaction ID", note: R.T("Modbus.NumeroDoPedidoAResposta"));
                c.U16BE("Protocol ID", v => v == 0 ? "0 (Modbus)" : R.F("Modbus2.InesperadoDeveriaSer0", v));
                var length = c.U16BE(R.T("Modbus2.Comprimento"), v => $"{v} bytes", R.T("Modbus.BytesQueVemDepoisDeste"));
                unit = c.U8("Unit ID", note: R.T("Modbus.EmGatewayTCPserialIndicaO"));
                if (length != c.Length - 6) c.Warn(R.F("Modbus2.OCampoComprimentoDizBytes", length, c.Length - 6));
            }

            DecodePdu(c, request, pduEnd, out var summary);
            c.Frame.Summary = $"Unit {unit} · {summary}";

            if (rtu && c.Length >= 4)
            {
                c.Position = c.Length - 2;
                c.Layer(R.T("Modbus.ModbusRTUVerificacao"));
                var received = (ushort)(c.Data[^2] | (c.Data[^1] << 8));
                var expected = Crc16(c.Data.AsSpan(0, c.Length - 2));
                c.Field(2, "CRC-16", $"0x{received:X4}",
                    received == expected ? R.T("Modbus.CorretoOPacoteChegouSem") : R.F("Modbus.ERRADOOCertoSeria0x", expected));
                if (received != expected) c.Warn(R.T("Modbus.CRCNaoConfereOPacote"));
            }
        });
    }

    private static void DecodePdu(FrameCursor c, bool request, int pduEnd, out string summary)
    {
        c.Layer(request ? R.T("Modbus.ModbusPDURequisicao") : R.T("Modbus.ModbusPDUResposta"));
        var function = c.U8(R.T("Modbus.CodigoDeFuncao"), f => (f & 0x80) != 0
            ? R.F("Modbus.0xExcecaoDaFuncao0x", f, f & 0x7F)
            : $"0x{f:X2} ({ModbusDescriber.FunctionName(f)})");

        if ((function & 0x80) != 0)
        {
            var code = c.U8(R.T("Modbus.CodigoDeExcecao"), e => $"0x{e:X2}", ModbusException.Describe(c.Data[c.Position]));
            summary = R.F("Modbus.EXCECAONaFC", function & 0x7F, ModbusException.Describe(code));
            return;
        }

        var name = ModbusDescriber.FunctionName(function);
        var area = function switch
        {
            0x01 or 0x05 or 0x0F => "CO",
            0x02 => "DI",
            0x03 or 0x06 or 0x10 => "HR",
            0x04 => "IR",
            _ => string.Empty
        };
        var classicBase = area switch { "CO" => 1, "DI" => 10001, "IR" => 30001, _ => 40001 };
        string Address(ushort a) => area.Length == 0 ? a.ToString() : R.F("Modbus.Classico", a, area, a, classicBase + a);

        switch (function)
        {
            case 0x01 or 0x02 or 0x03 or 0x04 when request:
            {
                var start = c.U16BE(R.T("Modbus.EnderecoInicial"), Address, R.T("Modbus.OffsetComecandoEm0"));
                var count = c.U16BE(R.T("Modbus.Quantidade"), q => function <= 0x02 ? $"{q} bit(s)" : $"{q} registrador(es)",
                    function <= 0x02 ? R.T("Modbus.Maximo2000PorPedido") : R.T("Modbus.Maximo125PorPedido"));
                summary = R.F("Modbus.RequisicaoFC", function, name, area, start, count, (function <= 0x02 ? "bit(s)" : "registrador(es)"));
                return;
            }
            case 0x01 or 0x02:
            {
                var bytes = c.U8(R.T("Modbus.ContagemDeBytes"), b => $"{b} bytes");
                var start = c.Position;
                c.Bytes(Math.Max(0, Math.Min(bytes, pduEnd - c.Position)), "Bits", null, R.T("Modbus.CadaByteGuarda8Entradas"));
                var on = 0;
                for (var i = start; i < start + bytes && i < c.Length; i++) on += System.Numerics.BitOperations.PopCount(c.Data[i]);
                summary = R.F("Modbus.RespostaFCByteSBit", function, name, bytes, on);
                return;
            }
            case 0x03 or 0x04:
            {
                var bytes = c.U8(R.T("Modbus.ContagemDeBytes"), b => R.F("Modbus2.BytesRegistradorEs", b, b / 2));
                var count = Math.Min(bytes / 2, (pduEnd - c.Position) / 2);
                for (var i = 0; i < count; i++)
                {
                    var shown = i < 64;
                    var v = c.PeekU16BE();
                    if (shown)
                        c.Field(2, R.F("Modbus2.Registrador", i), R.F("Modbus.0xComSinal", v, v, (short)v), i == 0 ? R.T("Modbus.16BitsBigEndianO") : string.Empty, 1);
                    else
                        c.Position += 2;
                }
                if (count > 64) c.AddAt(c.Position - (count - 64) * 2, (count - 64) * 2, "…", R.F("Modbus2.MaisRegistradorEs", count - 64), level: 1);
                summary = R.F("Modbus.RespostaFCRegistradorEs", function, name, count);
                return;
            }
            case 0x05:
            {
                var address = c.U16BE(R.T("Modbus.Endereco"), Address);
                var value = c.U16BE(R.T("Modbus.Valor"), v => v switch { 0xFF00 => "0xFF00 = LIGA", 0x0000 => "0x0000 = DESLIGA", _ => R.F("Modbus.0xInvalidoSo0xFF00Ou", v) });
                summary = R.F("Modbus.Fc05Summary", request ? R.T("Modbus.Request") : R.T("Modbus.ResponseEcho"), name, address, value == 0xFF00 ? R.T("Modbus.On") : R.T("Modbus.Off"));
                return;
            }
            case 0x06:
            {
                var address = c.U16BE(R.T("Modbus.Endereco"), Address);
                var value = c.U16BE(R.T("Modbus.Valor"), v => R.F("Modbus.0xComSinal2", v, v, (short)v));
                summary = R.F("Modbus.Fc06Summary", request ? R.T("Modbus.Request") : R.T("Modbus.ResponseEcho"), name, address, value);
                return;
            }
            case 0x0F or 0x10 when request:
            {
                var start = c.U16BE(R.T("Modbus.EnderecoInicial"), Address);
                var count = c.U16BE(R.T("Modbus.Quantidade"), q => function == 0x0F ? $"{q} bit(s)" : $"{q} registrador(es)");
                var bytes = c.U8(R.T("Modbus.ContagemDeBytes"), b => $"{b} bytes");
                if (function == 0x10)
                {
                    for (var i = 0; i < bytes / 2 && c.Remaining >= 2 && c.Position + 2 <= pduEnd; i++)
                    {
                        var v = c.PeekU16BE();
                        c.Field(2, R.F("Modbus.ValorHR", i, start + i), $"{v} (0x{v:X4})", level: 1);
                    }
                }
                else
                {
                    c.Bytes(Math.Max(0, Math.Min(bytes, pduEnd - c.Position)), "Bits", null, R.T("Modbus.Bit0DoPrimeiroByte"));
                }
                summary = R.F("Modbus.RequisicaoFC", function, name, area, start, count, (function == 0x0F ? "bit(s)" : "registrador(es)"));
                return;
            }
            case 0x0F or 0x10:
            {
                var start = c.U16BE(R.T("Modbus.EnderecoInicial"), Address);
                var count = c.U16BE(R.T("Modbus.QuantidadeEscrita"), q => q.ToString());
                summary = R.F("Modbus.RespostaFCEscritoS", function, name, area, start, count);
                return;
            }
            case 0x2B:
            {
                c.U8(R.T("Modbus2.TipoMEI"), m => m == 0x0E ? "0x0E (Read Device Identification)" : $"0x{m:X2}");
                c.U8(R.T("Modbus.CodigoDeLeitura"), r => r switch { 1 => R.T("Modbus.1BasicaFabricanteCodigoRevisao"), 2 => "2 (normal)", 3 => R.T("Modbus2.3Estendida"), 4 => R.T("Modbus.4ObjetoEspecifico"), _ => r.ToString() });
                if (request)
                {
                    c.U8(R.T("Modbus2.IDDoObjetoInicial"), o => o.ToString());
                    summary = R.T("Modbus.RequisicaoFC2BReadDeviceIdentification");
                    return;
                }
                c.U8(R.T("Modbus.NivelDeConformidade"), l => $"0x{l:X2}");
                c.U8(R.T("Modbus.MorePackets"), m => m == 0xFF ? R.T("Modbus.Yes") : R.T("Modbus.Nao"));
                c.U8(R.T("Modbus.ProximoObjeto"), o => o.ToString());
                var objects = c.U8(R.T("Modbus.QuantidadeDeObjetos"), o => o.ToString());
                var parts = new List<string>();
                for (var i = 0; i < objects && pduEnd - c.Position >= 2; i++)
                {
                    var id = c.U8(R.T("Modbus2.IDDoObjeto"), o => o switch { 0 => R.T("Modbus2.0Fabricante"), 1 => R.T("Modbus.1CodigoDoProduto"), 2 => R.T("Modbus.2Revisao"), 3 => "3 (URL)", 4 => R.T("Modbus2.4NomeDoProduto"), 5 => R.T("Modbus2.5Modelo"), _ => o.ToString() }, level: 1);
                    var len = c.U8(R.T("Modbus.Tamanho"), l => $"{l} bytes", level: 1);
                    var text = c.Ascii(Math.Max(0, Math.Min(len, pduEnd - c.Position)), R.T("Modbus2.Texto"), level: 1);
                    if (id <= 2) parts.Add(text);
                }
                summary = R.F("Modbus.RespostaFC2BIdentificacao", string.Join(" · ", parts));
                return;
            }
            default:
                if (pduEnd > c.Position) c.Bytes(pduEnd - c.Position, R.T("Modbus.DadosDaFuncao"), null, R.T("Modbus.FuncaoNaoDecodificada"));
                summary = $"FC{function:X2} {name}";
                return;
        }
    }

    /// <summary>CRC-16/MODBUS (polynomial 0xA001, initial value 0xFFFF).</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}
