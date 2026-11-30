using FieldProbe.Core;

namespace FieldProbe.Drivers.Siemens;

/// <summary>Explica byte a byte um pacote S7: TPKT · COTP · S7comm (Setup, Read/Write Var, leitura de SZL).</summary>
public static class S7FrameDecoder
{
    private static Dictionary<byte, string> Areas => new()
    {
        [0x81] = "I (entradas)",
        [0x82] = R.T("S7.Area.Q"),
        [0x83] = "M (marcadores)",
        [0x84] = "DB",
        [0x1C] = "C (contadores)",
        [0x1D] = "T (temporizadores)"
    };

    private static readonly Dictionary<byte, string> AreaPrefix = new()
    {
        [0x81] = "I", [0x82] = "Q", [0x83] = "M", [0x84] = "DB", [0x1C] = "C", [0x1D] = "T"
    };

    public static DecodedFrame Decode(byte[] data, FrameDirection direction) => FrameDecoding.Run("Siemens S7", data, c =>
    {
        // ---------- TPKT (RFC 1006) ----------
        c.Layer("TPKT (ISO-on-TCP)");
        c.U8(R.T("S7.Versao"), v => v == 3 ? "3" : R.F("S7.DeveriaSer3", v));
        c.U8(R.T("S7.Reservado"), note: R.T("S7.Sempre0"));
        var total = c.U16BE(R.T("S7.ComprimentoTotal"), v => $"{v} bytes", R.T("S7.OPacoteInteiroIncluindoEste"));
        if (total != c.Length) c.Warn(R.F("S7.OTPKTDizBytesMas", total, c.Length));

        // ---------- COTP (ISO 8073) ----------
        c.Layer("COTP (ISO 8073)");
        var cotpLength = c.U8(R.T("S7.ComprimentoDoCOTP"), v => $"{v} bytes", R.T("S7.BytesDoCOTPDepoisDeste"));
        var pduType = c.U8(R.T("S7.TipoDePDU"), t => t switch
        {
            0xE0 => R.T("S7.0xE0CRPedidoDeConexao"),
            0xD0 => R.T("S7.0xD0CCConexaoAceita"),
            0xF0 => R.T("S7.0xF0DTDados"),
            0x80 => R.T("S7.0x80DRDesconexao"),
            0x70 => R.T("S7.0x70ERErro"),
            _ => $"0x{t:X2}"
        });

        if (pduType is 0xE0 or 0xD0)
        {
            c.U16BE(R.T("S7.ReferenciaDeDestino"), FrameCursor.Hex16);
            c.U16BE(R.T("S7.ReferenciaDeOrigem"), FrameCursor.Hex16);
            c.U8(R.T("S7.Classe"), v => $"0x{v:X2}");
            var end = 5 + cotpLength; // TPKT (4) + byte de comprimento (1) + COTP
            while (c.Position + 2 <= end && c.Position + 2 <= c.Length)
            {
                var code = c.PeekU8();
                var len = c.PeekU8(1);
                var name = code switch { 0xC0 => R.T("S7.TamanhoDoTPDU"), 0xC1 => R.T("S7.TSAPDeOrigem"), 0xC2 => R.T("S7.TSAPDeDestino"), _ => R.F("S7.Parametro0x", code) };
                c.U8(name + R.T("S7.Codigo"), FrameCursor.Hex8, level: 1);
                c.U8(name + R.T("S7.Tamanho"), v => $"{v} byte(s)", level: 1);
                if (code == 0xC2 && len == 2)
                {
                    var type = c.PeekU8();
                    var rackSlot = c.PeekU8(1);
                    c.Field(2, name, $"0x{type:X2}{rackSlot:X2}",
                        R.F("S7.TipoRackSlot", (type switch { 1 => "PG", 2 => "OP", 3 => R.T("S7.S7Basico"), _ => type.ToString() }), rackSlot >> 5, rackSlot & 0x1F), 1);
                }
                else if (code == 0xC0 && len == 1)
                {
                    var size = c.PeekU8();
                    c.Field(1, name, $"0x{size:X2} = {1 << size} bytes", level: 1);
                }
                else
                {
                    c.Bytes(len, name, level: 1);
                }
            }
            c.Frame.Summary = pduType == 0xE0
                ? R.T("S7.COTPConnectionRequestPedindoConexao")
                : R.T("S7.COTPConnectionConfirmACPU");
            return;
        }

        if (pduType != 0xF0)
        {
            c.Rest(R.T("S7.DadosDoCOTP"));
            c.Frame.Summary = "COTP · " + (pduType == 0x80 ? R.T("S7.Desconexao") : $"PDU 0x{pduType:X2}");
            return;
        }

        c.U8(R.T("S7.NumeroDoTPDUEOT"), v => (v & 0x80) != 0 ? R.F("S7.0xUltimoFragmento", v) : R.F("S7.0xHaMaisFragmentos", v));
        if (c.Remaining == 0)
        {
            c.Frame.Summary = R.T("S7.COTPDTSemDados");
            return;
        }

        DecodeS7(c, direction);
    });

    private static void DecodeS7(FrameCursor c, FrameDirection direction)
    {
        c.Layer(R.T("S7.S7commCabecalho"));
        c.U8("Protocol ID", v => v == 0x32 ? "0x32 (S7comm)" : R.F("S7.0xNaoES7commClassico", v));
        var rosctr = c.U8(R.T("S7.TipoDeMensagemROSCTR"), r => r switch
        {
            1 => R.T("S7.1JobPedido"),
            2 => "2 (Ack)",
            3 => R.T("S7.3AckDataRespostaCom"),
            7 => R.T("S7.7UserdataFuncoesDeSistema"),
            _ => r.ToString()
        });
        c.U16BE(R.T("S7.Reservado"), FrameCursor.Hex16);
        c.U16BE(R.T("S7.ReferenciaDoPDU"), note: R.T("S7.ARespostaVoltaComO"));
        var paramLength = c.U16BE(R.T("S7.TamanhoDosParametros"), v => $"{v} bytes");
        var dataLength = c.U16BE(R.T("S7.TamanhoDosDados"), v => $"{v} bytes");
        if (rosctr is 2 or 3)
        {
            var errClass = c.U8(R.T("S7.ClasseDeErro"), v => v == 0 ? R.T("S7.0SemErro") : $"0x{v:X2} ({ErrorClass(v)})");
            c.U8(R.T("S7.CodigoDeErro"), v => $"0x{v:X2}");
            if (errClass != 0) c.Warn(R.F("S7.ACPURespondeuComErro", ErrorClass(errClass)));
        }

        var paramStart = c.Position;
        var dataStart = paramStart + paramLength;

        if (rosctr == 7)
        {
            DecodeUserdata(c, paramLength, dataLength, dataStart);
            return;
        }

        if (paramLength == 0)
        {
            c.Frame.Summary = R.T("S7.S7commSemParametros");
            return;
        }

        c.Layer(R.T("S7.S7commParametros"));
        var function = c.U8(R.T("S7.Funcao"), f => f switch
        {
            0xF0 => "0xF0 (Setup Communication)",
            0x04 => R.T("S7.0x04ReadVarLerVariaveis"),
            0x05 => R.T("S7.0x05WriteVarEscreverVariaveis"),
            0x1A => "0x1A (Request download)",
            0x1D => "0x1D (Start upload)",
            0x28 => R.T("S7.0x28PLCControlExRUN"),
            0x29 => "0x29 (PLC stop)",
            _ => $"0x{f:X2}"
        });

        switch (function)
        {
            case 0xF0:
            {
                c.U8(R.T("S7.Reservado"), FrameCursor.Hex8);
                c.U16BE(R.T("S7.MaxPedidosParalelosChamador"), v => v.ToString());
                c.U16BE(R.T("S7.MaxPedidosParalelosChamado"), v => v.ToString());
                var pdu = c.U16BE(R.T("S7.TamanhoDoPDU"), v => $"{v} bytes", R.T("S7.MaiorPacoteS7QueOs"));
                c.Frame.Summary = direction == FrameDirection.Tx
                    ? R.F("S7.S7SetupCommunicationPedindoPDU", pdu)
                    : R.F("S7.S7SetupCommunicationCPUAceitou", pdu);
                return;
            }
            case 0x04 or 0x05:
            {
                var count = c.U8(R.T("S7.QuantidadeDeItens"), v => v.ToString());
                var isRead = function == 0x04;
                var items = new List<string>();
                if (rosctr == 1)
                {
                    for (var i = 0; i < count && c.Position < dataStart; i++)
                        items.Add(DecodeItemAddress(c, i));
                }
                c.Position = dataStart;
                if (dataLength > 0)
                {
                    c.Layer(R.T("S7.S7commDados"));
                    var errors = 0;
                    var errorTexts = new List<string>();
                    for (var i = 0; i < count && c.Remaining > 0; i++)
                    {
                        if (!isRead && rosctr == 3)
                        {
                            var rc = c.U8(R.F("S7.ItemResultado", i + 1), ReturnCode, level: 1);
                            if (rc != 0xFF)
                            {
                                errors++;
                                errorTexts.Add(R.F("S7.ItemByte", i + 1, c.Position - 1, ReturnCode(rc)));
                            }
                            continue;
                        }
                        var code = c.U8(R.F("S7.ItemResultado", i + 1), ReturnCode, level: 1);
                        if (code != 0xFF && code != 0x00)
                        {
                            errors++;
                            errorTexts.Add(R.F("S7.ItemByte", i + 1, c.Position - 1, ReturnCode(code)));
                        }
                        var transport = c.U8(R.F("S7.ItemTipoDeTransporte", i + 1), Transport, level: 1);
                        var size = c.U16BE(R.F("S7.ItemTamanho", i + 1), v => (transport is 0x03 or 0x04 or 0x05) ? $"{v} bits" : $"{v} bytes", level: 1);
                        var bytes = (transport is 0x03 or 0x04 or 0x05) ? (size + 7) / 8 : size;
                        if (code == 0xFF || (rosctr == 1 && !isRead))
                        {
                            if (bytes > 0) c.Bytes(Math.Min(bytes, c.Remaining), R.F("S7.ItemValor", i + 1), ValuePreview(c, bytes), level: 1);
                            if (bytes % 2 == 1 && i < count - 1 && c.Remaining > 0) c.Field(1, R.T("S7.Preenchimento"), "0x00", R.T("S7.AlinhaOProximoItemEm"), 1);
                        }
                    }
                    foreach (var text in errorTexts.Take(5)) c.Warn(R.F("S7.ErroNo", text));
                    if (errorTexts.Count > 5) c.Warn(R.F("S7.EMaisItemNsCom", errorTexts.Count - 5));
                    c.Frame.Summary = R.F("S7.S7RespostaComItemNs", (isRead ? "Read Var" : "Write Var"), count, (errors > 0 ? R.F("S7.ComErro", errors) : string.Empty));
                    return;
                }
                c.Frame.Summary = rosctr == 1
                    ? R.F("S7.S7ItemNs", (isRead ? "Read Var" : "Write Var"), count, string.Join(", ", items.Take(4)), (items.Count > 4 ? ", …" : string.Empty))
                    : R.F("S7.S7ConfirmacaoDeItemNs", (isRead ? "Read Var" : "Write Var"), count);
                return;
            }
            default:
                if (c.Position < dataStart) c.Bytes(Math.Min(dataStart - c.Position, c.Remaining), R.T("S7.Parametros"), level: 1);
                c.Frame.Summary = R.F("S7.S7commFuncao0x", function);
                return;
        }
    }

    /// <summary>Item de endereço do Read/Write Var (12 bytes: área, DB, byte.bit, tamanho).</summary>
    private static string DecodeItemAddress(FrameCursor c, int index)
    {
        var p = $"Item {index + 1}";
        c.U8(R.F("S7.Especificacao", p), v => v == 0x12 ? R.T("S7.0x12Variavel") : $"0x{v:X2}", level: 1);
        var len = c.U8(R.F("S7.TamanhoDoItem", p), v => $"{v} bytes", level: 1);
        var syntax = c.U8(R.F("S7.Sintaxe", p), v => v == 0x10 ? R.T("S7.0x10S7ANYAreaEndereco") : $"0x{v:X2}", level: 1);
        if (syntax != 0x10)
        {
            if (len > 2) c.Bytes(Math.Min(len - 2, c.Remaining), R.F("S7.Endereco", p), level: 1);
            return $"item {index + 1}";
        }
        var transport = c.U8(R.F("S7.Tipo", p), v => v switch
        {
            0x01 => "0x01 (BIT)", 0x02 => "0x02 (BYTE)", 0x03 => "0x03 (CHAR)", 0x04 => "0x04 (WORD)",
            0x05 => "0x05 (INT)", 0x06 => "0x06 (DWORD)", 0x07 => "0x07 (DINT)", 0x08 => "0x08 (REAL)",
            _ => $"0x{v:X2}"
        }, level: 1);
        var count = c.U16BE(R.F("S7.Quantidade", p), v => v.ToString(), level: 1);
        var db = c.U16BE(R.F("S7.NumeroDoDB", p), v => v == 0 ? R.T("S7.0NaoEDB") : v.ToString(), level: 1);
        var area = c.U8(R.F("S7.Area", p), a => Areas.TryGetValue(a, out var n) ? $"0x{a:X2} = {n}" : $"0x{a:X2}", level: 1);
        var b0 = c.PeekU8();
        var b1 = c.PeekU8(1);
        var b2 = c.PeekU8(2);
        var bitAddress = (b0 << 16) | (b1 << 8) | b2;
        var byteOffset = bitAddress >> 3;
        var bit = bitAddress & 7;
        var address = FormatAddress(area, db, byteOffset, bit, transport, count);
        c.Field(3, R.F("S7.Endereco", p), R.F("S7.BitByte", bitAddress, byteOffset, bit), $"→ {address}", 1);
        return address;
    }

    private static string FormatAddress(byte area, ushort db, int byteOffset, int bit, byte transport, ushort count)
    {
        var prefix = AreaPrefix.TryGetValue(area, out var p) ? p : R.F("S7.Area0x", area);
        if (transport == 0x01)
            return area == 0x84 ? $"DB{db}.DBX{byteOffset}.{bit}" : $"{prefix}{byteOffset}.{bit}";
        var size = transport switch { 0x04 or 0x05 => 2, 0x06 or 0x07 or 0x08 => 4, _ => 1 } * count;
        var letter = size switch { 2 => "W", 4 => "D", _ => "B" };
        var suffix = (size is 1 or 2 or 4) ? string.Empty : $" ({size} bytes)";
        return area == 0x84 ? $"DB{db}.DB{letter}{byteOffset}{suffix}" : $"{prefix}{letter}{byteOffset}{suffix}";
    }

    private static void DecodeUserdata(FrameCursor c, ushort paramLength, ushort dataLength, int dataStart)
    {
        c.Layer(R.T("S7.S7commParametrosUserdata"));
        c.Bytes(3, R.T("S7.CabecalhoDeParametros"), note: R.T("S7.000112ParametrosDe"));
        c.U8(R.T("S7.Tamanho2"), v => $"{v} bytes");
        c.U8(R.T("S7.Metodo"), v => v switch { 0x11 => R.T("S7.0x11Pedido"), 0x12 => R.T("S7.0x12Resposta"), _ => $"0x{v:X2}" });
        var typeGroup = c.U8(R.T("S7.TipoGrupoDeFuncao"), v =>
        {
            var type = (v >> 4) switch { 4 => R.T("S7.Pedido"), 8 => R.T("S7.Resposta"), 0 => "push", _ => (v >> 4).ToString() };
            var group = (v & 0x0F) switch
            {
                1 => R.T("S7.ModoDeProgramacao"), 2 => R.T("S7.DadosCiclicos"), 3 => R.T("S7.Blocks"), 4 => R.T("S7.CPUSZLEDiagnostico"),
                5 => R.T("S7.Seguranca2"), 7 => R.T("S7.Relogio"), _ => (v & 0x0F).ToString()
            };
            return $"0x{v:X2} ({type} · {group})";
        });
        var sub = c.U8(R.T("S7.Subfuncao"), v => (typeGroup & 0x0F) == 4 && v == 1 ? R.T("S7.0x01ReadSZLLerLista") : $"0x{v:X2}");
        c.U8(R.T("S7.Sequencia"), v => v.ToString());
        if (c.Position < dataStart) c.Bytes(Math.Min(dataStart - c.Position, c.Remaining), R.T("S7.RestanteDosParametros"), level: 1);
        c.Position = dataStart;

        if (dataLength == 0 || c.Remaining == 0)
        {
            c.Frame.Summary = R.T("S7.S7UserdataSemDados");
            return;
        }

        c.Layer(R.T("S7.S7commDadosUserdata"));
        var rc = c.U8(R.T("S7.Resultado"), ReturnCode);
        c.U8(R.T("S7.TipoDeTransporte"), Transport);
        var length = c.U16BE(R.T("S7.Tamanho2"), v => $"{v} bytes");
        if ((typeGroup & 0x0F) != 4 || sub != 1 || c.Remaining < 4)
        {
            c.Rest(R.T("S7.Dados"));
            c.Frame.Summary = R.F("S7.S7UserdataGrupoSubfuncao0x", typeGroup & 0x0F, sub);
            return;
        }

        var szl = c.U16BE(R.T("S7.IDDaSZL"), v => $"0x{v:X4} ({SzlName(v)})");
        var index = c.U16BE(R.T("S7.Indice"), v => $"0x{v:X4}");
        if (rc != 0xFF || length <= 4 || c.Remaining < 4)
        {
            c.Frame.Summary = R.F("S7.S7ReadSZLPedidoDa", szl, SzlName(szl), index);
            return;
        }

        var recordLength = c.U16BE(R.T("S7.TamanhoDeCadaRegistro"), v => $"{v} bytes");
        var records = c.U16BE(R.T("S7.QuantidadeDeRegistros"), v => v.ToString());
        for (var i = 0; i < records && c.Remaining > 0; i++)
        {
            var take = Math.Min(recordLength, c.Remaining);
            var preview = (szl is 0x0011 or 0x001C) ? $"\"{FrameCursor.Printable(c.Data.AsSpan(c.Position + 2, Math.Max(0, Math.Min(take - 2, 32))))}\"" : null;
            c.Bytes(take, R.F("S7.Registro", i + 1), preview, level: 1);
        }
        c.Frame.Summary = R.F("S7.S7ReadSZLRespostaDa", szl, SzlName(szl), records);
    }

    private static string SzlName(ushort id) => id switch
    {
        0x0011 => R.T("S7.IdentificacaoDoModuloCodigoDe"),
        0x001C => R.T("S7.IdentificacaoNomeNumeroDeSerie"),
        0x0424 => R.T("S7.ModoDeOperacaoDaCPU"),
        0x0132 => R.T("S7.EstadoDeComunicacaoProtecao"),
        0x0074 => R.T("S7.LEDsDaCPU"),
        0x00A0 or 0x01A0 => R.T("S7.BufferDeDiagnostico2"),
        _ => R.T("S7.ListaDeEstadoDoSistema")
    };

    private static string ReturnCode(byte code) => code switch
    {
        0xFF => "0xFF (OK)",
        0x00 => R.T("S7.0x00ReservadoPedido"),
        0x01 => R.T("S7.0x01ErroDeHardware"),
        0x03 => R.T("S7.0x03AcessoNegadoDBOtimizado"),
        0x05 => R.T("S7.0x05EnderecoAlemDoTamanho"),
        0x06 => R.T("S7.0x06TipoDeDadoNao"),
        0x07 => R.T("S7.0x07TipoDeDadoInconsistente"),
        0x0A => R.T("S7.0x0AObjetoNaoExisteDB"),
        _ => $"0x{code:X2}"
    };

    private static string Transport(byte t) => t switch
    {
        0x00 => R.T("S7.0x00Nenhum"),
        0x03 => R.T("S7.0x03BITTamanhoEmBits"),
        0x04 => R.T("S7.0x04BYTEWORDDWORDTamanho"),
        0x05 => R.T("S7.0x05INTEGERTamanhoEmBits"),
        0x07 => "0x07 (REAL)",
        0x09 => R.T("S7.0x09OCTETSTRINGTamanhoEm"),
        _ => $"0x{t:X2}"
    };

    private static string ErrorClass(byte v) => v switch
    {
        0x81 => R.T("S7.ErroNaAplicacao"),
        0x82 => R.T("S7.ErroNoObjeto"),
        0x83 => R.T("S7.SemRecursos"),
        0x84 => R.T("S7.ErroDeServico"),
        0x85 => R.T("S7.ErroDeFornecimento"),
        0x87 => R.T("S7.ErroDeAcesso"),
        _ => R.F("S7.Classe0x", v)
    };

    /// <summary>Valor lido em formatos comuns (1, 2 ou 4 bytes).</summary>
    private static string? ValuePreview(FrameCursor c, int bytes)
    {
        if (c.Remaining < bytes) return null;
        var s = c.Data.AsSpan(c.Position, bytes);
        return bytes switch
        {
            1 => $"0x{s[0]:X2} = {s[0]} (bits {Convert.ToString(s[0], 2).PadLeft(8, '0')})",
            2 => $"{FrameCursor.HexOf(s)} = Int {(short)((s[0] << 8) | s[1])}",
            4 => $"{FrameCursor.HexOf(s)} = DInt {(s[0] << 24) | (s[1] << 16) | (s[2] << 8) | s[3]} · Real {BitConverter.Int32BitsToSingle((s[0] << 24) | (s[1] << 16) | (s[2] << 8) | s[3]):0.####}",
            _ => null
        };
    }
}
