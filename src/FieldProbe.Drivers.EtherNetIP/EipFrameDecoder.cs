using System.Buffers.Binary;
using FieldProbe.Core;

namespace FieldProbe.Drivers.EtherNetIP;

/// <summary>Explains an EtherNet/IP packet byte by byte: encapsulation · CPF items · CIP message.</summary>
public static class EipFrameDecoder
{
    public static DecodedFrame Decode(byte[] data, FrameDirection direction) => FrameDecoding.Run("EtherNet/IP", data, c =>
    {
        c.Layer(R.T("Eip.EtherNetIPEncapsulamento24Bytes"));
        var command = c.U16LE(R.T("Eip.Comando"), v => $"0x{v:X4} ({CommandName(v)})");
        var length = c.U16LE(R.T("Eip.TamanhoDosDados"), v => $"{v} bytes", R.T("Eip.BytesDepoisDesteCabecalhoDe"));
        c.U32LE("Session handle", FrameCursor.Hex32, R.T("Eip.NumeroDaSessaoAbertaPelo"));
        var status = c.U32LE("Status", v => v == 0 ? R.T("Eip.0Sucesso") : $"0x{v:X8}", "");
        if (status != 0) c.Warn(CipErrors.DescribeEncapsulation(status));
        c.Bytes(8, "Sender context", note: R.T("Eip.ValorLivreDoClienteVolta"));
        c.U32LE(R.T("Eip.Opcoes"), v => v.ToString());
        if (length != c.Length - 24) c.Warn(R.F("Eip.OCabecalhoDizBytesDe", length, c.Length - 24));

        var request = direction == FrameDirection.Tx;
        switch (command)
        {
            case 0x0065:
                c.Layer("RegisterSession");
                if (c.Remaining >= 4)
                {
                    c.U16LE(R.T("Eip.VersaoDoProtocolo"), v => v.ToString());
                    c.U16LE(R.T("Eip.Opcoes"), v => v.ToString());
                }
                c.Frame.Summary = request ? R.T("Eip.RegisterSessionAbrindoSessao") : R.F("Eip.RegisterSessionSessaoAbertaHandle0x", BinaryPrimitives.ReadUInt32LittleEndian(c.Data.AsSpan(4)));
                return;
            case 0x0066:
                c.Frame.Summary = R.T("Eip.UnRegisterSessionFechandoASessao");
                return;
            case 0x0063 when request || c.Remaining == 0:
                c.Frame.Summary = R.T("Eip.ListIdentityPerguntandoQuemEO");
                return;
            case 0x0063:
                DecodeListIdentity(c);
                return;
            case 0x0004:
                c.Rest(R.T("Eip.Servicos"));
                c.Frame.Summary = request ? R.T("Eip.ListServicesPergunta") : R.T("Eip.ListServicesResposta");
                return;
            case 0x006F or 0x0070:
                DecodeCpf(c, command, request);
                return;
            default:
                c.Rest(R.T("Eip.Dados"));
                c.Frame.Summary = R.F("Eip.Comando0x", command);
                return;
        }
    });

    private static void DecodeCpf(FrameCursor c, ushort command, bool request)
    {
        c.Layer(command == 0x006F ? R.T("Eip.SendRRDataMensagemSemConexao") : R.T("Eip.SendUnitDataMensagemConectada"));
        c.U32LE("Interface handle", v => v == 0 ? "0 (CIP)" : v.ToString());
        c.U16LE("Timeout", v => $"{v} s");
        var items = c.U16LE(R.T("Eip.QuantidadeDeItensCPF"), v => v.ToString());

        for (var i = 0; i < items && c.Remaining >= 4; i++)
        {
            var type = c.U16LE(R.F("Eip.ItemTipo", i + 1), t => $"0x{t:X4} ({ItemName(t)})", level: 1);
            var size = c.U16LE(R.F("Eip.ItemTamanho", i + 1), v => $"{v} bytes", level: 1);
            if (size == 0) continue;
            if (type == 0x00A1 && size == 4)
            {
                c.U32LE("Connection ID", FrameCursor.Hex32, R.T("Eip.ConexaoCriadaPeloForwardOpen"), 1);
                continue;
            }
            if (type is 0x00B2 or 0x00B1)
            {
                var end = Math.Min(c.Position + size, c.Length);
                if (type == 0x00B1) c.U16LE(R.T("Eip.Sequencia"), v => v.ToString(), R.T("Eip.ContaAsMensagensDaConexao"), 1);
                DecodeCip(c, end, request, "CIP");
                c.Position = end;
                continue;
            }
            c.Bytes(Math.Min(size, c.Remaining), R.F("Eip.ItemDados", i + 1), level: 1);
        }
    }

    /// <summary>CIP message: service + path (request) or service + status (reply).</summary>
    private static void DecodeCip(FrameCursor c, int end, bool request, string title)
    {
        c.Layer(title + (request ? R.T("Eip.Pedido") : R.T("Eip.Resposta")));
        var service = c.U8(R.T("Eip.Servico"), s => $"0x{s:X2} ({ServiceName((byte)(s & 0x7F))}{((s & 0x80) != 0 ? R.T("Eip.Resposta") : string.Empty)})");
        var code = (byte)(service & 0x7F);

        if ((service & 0x80) != 0)
        {
            c.U8(R.T("Eip.Reservado"), FrameCursor.Hex8);
            var general = c.U8(R.T("Eip.StatusGeral"), g => $"0x{g:X2}", CipErrors.Describe(c.Data[c.Position], null));
            var extSize = c.U8(R.T("Eip.TamanhoDoStatusEstendido"), v => $"{v} word(s)");
            ushort? extended = null;
            for (var i = 0; i < extSize && c.Position + 2 <= end; i++)
            {
                var ext = c.U16LE(R.T("Eip.StatusEstendido"), FrameCursor.Hex16, level: 1);
                extended ??= ext;
            }
            var description = CipErrors.Describe(general, extended);
            if (general != 0 && general != 0x06) c.Warn(R.F("Eip.OEquipamentoRespondeuComErro", description));

            if (code is 0x4C or 0x52 && general is 0 or 0x06 && end - c.Position >= 2 && title == "CIP")
            {
                var type = c.U16LE(R.T("Eip.TipoDeDado"), t => $"0x{t:X4} ({CipErrors.TypeName(t)})");
                if (type == 0x02A0 && end - c.Position >= 2) c.U16LE(R.T("Eip.HandleDaEstrutura"), FrameCursor.Hex16);
                if (end > c.Position) c.Bytes(end - c.Position, R.T("Eip.Valor"), ValuePreview(c, type, end - c.Position), "little-endian");
            }
            else if (end > c.Position)
            {
                c.Bytes(end - c.Position, R.T("Eip.DadosDaResposta"));
            }
            c.Frame.Summary = R.F("Eip.CIPResposta", ServiceName(code), (general == 0 ? R.T("Eip.Sucesso") : description));
            return;
        }

        var pathWords = c.U8(R.T("Eip.TamanhoDoCaminho"), v => $"{v} word(s) = {v * 2} bytes", R.T("Eip.OCaminhoDizParaQual"));
        var pathEnd = Math.Min(c.Position + pathWords * 2, end);
        var path = DecodePath(c, pathEnd);
        c.Position = pathEnd;

        if (code == 0x52 && path.Contains(R.T("Eip.Seg.Class") + " 0x06"))
        {
            // Unconnected Send to the Connection Manager: carries another CIP message inside
            c.U8(R.T("Eip.TickDeTempo"), v => $"{v}");
            c.U8(R.T("Eip.TimeoutEmTicks"), v => $"{v}");
            var embedded = c.U16LE(R.T("Eip.TamanhoDaMensagemEmbutida"), v => $"{v} bytes");
            var embeddedEnd = Math.Min(c.Position + embedded, end);
            DecodeCip(c, embeddedEnd, request, R.T("Eip.CIPEmbutidoDestinoFinal"));
            c.Position = embeddedEnd;
            if (embedded % 2 == 1 && c.Position < end) c.Field(1, R.T("Eip.Preenchimento"), "0x00", R.T("Eip.AlinhaEmWord"));
            if (c.Position + 2 <= end)
            {
                c.Layer(R.T("Eip.UnconnectedSendRota"));
                var routeWords = c.U8(R.T("Eip.TamanhoDaRota"), v => $"{v} word(s)");
                c.U8(R.T("Eip.Reservado"), FrameCursor.Hex8);
                if (routeWords > 0 && c.Position < end)
                {
                    var route = c.Data.AsSpan(c.Position, Math.Min(routeWords * 2, end - c.Position)).ToArray();
                    c.Bytes(route.Length, R.T("Eip.RotaPath"), FrameCursor.HexOf(route), RouteText(route));
                }
            }
            c.Frame.Summary = $"CIP Unconnected Send · {c.Frame.Summary}";
            return;
        }

        if (code is 0x4C or 0x52 && end - c.Position >= 2)
            c.U16LE(R.T("Eip.QuantidadeDeElementos"), v => v.ToString());
        if (code == 0x52 && end - c.Position >= 4)
            c.U32LE(R.T("Eip.DeslocamentoBytes"), v => v.ToString(), R.T("Eip.LeituraFragmentadaAPartirDe"));
        if (end > c.Position)
            c.Bytes(end - c.Position, R.T("Eip.DadosDoServico"));

        c.Frame.Summary = $"CIP {ServiceName(code)} · {path}";
    }

    private static string DecodePath(FrameCursor c, int pathEnd)
    {
        var parts = new List<string>();
        while (c.Position < pathEnd)
        {
            var segment = c.PeekU8();
            if (segment == 0x91)
            {
                var len = c.PeekU8(1);
                c.Field(2, R.T("Eip.SegmentoSimbolico"), R.F("Eip.0x91Caracteres", len), R.T("Eip.NomeDoTagANSI"), 1);
                var name = c.Ascii(Math.Min(len, pathEnd - c.Position), R.T("Eip.Nome"), level: 2);
                parts.Add(name);
                if (len % 2 == 1 && c.Position < pathEnd) c.Field(1, R.T("Eip.Preenchimento"), "0x00", level: 2);
                continue;
            }
            if ((segment & 0xE0) == 0x20)
            {
                var kind = (segment & 0x1C) >> 2;
                var wide = (segment & 0x03) == 1;
                var label = kind switch { 0 => R.T("Eip.Seg.Class"), 1 => R.T("Eip.Instancia"), 2 => R.T("Eip.Seg.Element"), 3 => R.T("Eip.PontoDeConexao"), 4 => R.T("Eip.Seg.Attribute"), _ => R.T("Eip.Logico") };
                int value;
                int size;
                if (wide && c.Position + 4 <= pathEnd)
                {
                    value = BinaryPrimitives.ReadUInt16LittleEndian(c.Data.AsSpan(c.Position + 2));
                    size = 4;
                }
                else
                {
                    value = c.PeekU8(1);
                    size = 2;
                }
                var known = kind == 0 ? ClassName(value) : string.Empty;
                c.Field(size, R.F("Eip.SegmentoLogico", label), $"0x{value:X2}{(known.Length > 0 ? $" ({known})" : string.Empty)}", level: 1);
                parts.Add(kind == 2 ? $"[{value}]" : $"{label} 0x{value:X2}");
                continue;
            }
            if ((segment & 0xE0) == 0x00)
            {
                var port = segment & 0x0F;
                var link = c.PeekU8(1);
                c.Field(2, R.T("Eip.SegmentoDePorta"), R.F("Eip.PortaEndereco", port, link), R.T("Eip.Porta1BackplaneOEndereco"), 1);
                parts.Add(R.F("Eip.PortaSlot", port, link));
                continue;
            }
            c.Bytes(pathEnd - c.Position, R.T("Eip.Caminho"), level: 1);
            break;
        }
        return string.Join(" · ", parts);
    }

    private static void DecodeListIdentity(FrameCursor c)
    {
        c.Layer(R.T("Eip.ListIdentityResposta"));
        c.U16LE(R.T("Eip.QuantidadeDeItens"), v => v.ToString());
        c.U16LE(R.T("Eip.TipoDoItem"), t => R.F("Eip.0xIdentidadeCIP", t));
        c.U16LE(R.T("Eip.TamanhoDoItem"), v => $"{v} bytes");
        c.U16LE(R.T("Eip.VersaoDoEncapsulamento"), v => v.ToString());
        c.Bytes(16, R.T("Eip.EnderecoDeSocket"), note: R.T("Eip.FamiliaPortaTCPEIP"));
        var vendor = c.U16LE(R.T("Eip.FabricanteVendorID"), v => v switch { 1 => "1 (Rockwell Automation)", 2 => "2 (Namco)", 0x2C => "44 (Omron)", 0x11B => "283 (Schneider)", _ => v.ToString() });
        c.U16LE(R.T("Eip.TipoDeEquipamento"), t => t switch { 0x0E => R.T("Eip.14ControladorCLP"), 0x0C => R.T("Eip.12AdaptadorDeComunicacao"), 0x02 => R.T("Eip.2InversorCA"), 0x2B => R.T("Eip.43EquipamentoGenerico"), _ => t.ToString() });
        c.U16LE(R.T("Eip.CodigoDoProduto"), v => v.ToString());
        var major = c.U8(R.T("Eip.RevisaoMaior"), v => v.ToString());
        var minor = c.U8(R.T("Eip.RevisaoMenor"), v => v.ToString());
        c.U16LE("Status", s => $"0x{s:X4}", R.T("Eip.BitsDeFalhaEEstado"));
        c.U32LE(R.T("Eip.NumeroDeSerie"), FrameCursor.Hex32);
        var nameLength = c.U8(R.T("Eip.TamanhoDoNome"), v => $"{v} caracteres");
        var name = c.Ascii(Math.Min(nameLength, c.Remaining), R.T("Eip.NomeDoProduto"));
        if (c.Remaining > 0) c.U8(R.T("Eip.Estado"), s => s switch { 3 => R.T("Eip.3Operando"), 4 => R.T("Eip.4FalhaRecuperavel"), 5 => R.T("Eip.5FalhaGrave"), 255 => R.T("Eip.255PadraoNaoInformado"), _ => s.ToString() });
        c.Frame.Summary = R.F("Eip.ListIdentityRevisaoFabricante", name, major, minor, vendor);
    }

    private static string? ValuePreview(FrameCursor c, ushort type, int bytes)
    {
        var s = c.Data.AsSpan(c.Position, Math.Min(bytes, c.Remaining));
        return type switch
        {
            0x00C1 when s.Length >= 1 => s[0] != 0 ? R.T("Eip.1Verdadeiro") : R.T("Eip.0Falso"),
            0x00C2 when s.Length >= 1 => ((sbyte)s[0]).ToString(),
            0x00C3 when s.Length >= 2 => BinaryPrimitives.ReadInt16LittleEndian(s).ToString(),
            0x00C4 when s.Length >= 4 => BinaryPrimitives.ReadInt32LittleEndian(s).ToString(),
            0x00CA when s.Length >= 4 => BinaryPrimitives.ReadSingleLittleEndian(s).ToString("0.####"),
            0x00CB when s.Length >= 8 => BinaryPrimitives.ReadDoubleLittleEndian(s).ToString("0.######"),
            _ => null
        };
    }

    private static string RouteText(byte[] route) =>
        route.Length >= 2 && (route[0] & 0xE0) == 0 ? R.F("Eip.PortaSlotOPathDa", route[0] & 0x0F, route[1], route[0] & 0x0F, route[1]) : string.Empty;

    private static string CommandName(ushort command) => command switch
    {
        0x0004 => "ListServices",
        0x0063 => "ListIdentity",
        0x0064 => "ListInterfaces",
        0x0065 => "RegisterSession",
        0x0066 => "UnRegisterSession",
        0x006F => R.T("Eip.SendRRDataMensagemSemConexao"),
        0x0070 => R.T("Eip.SendUnitDataMensagemConectada"),
        _ => R.T("Eip.Desconhecido")
    };

    private static string ItemName(ushort type) => type switch
    {
        0x0000 => R.T("Eip.EnderecoNulo"),
        0x000C => R.T("Eip.IdentidadeCIP"),
        0x00A1 => R.T("Eip.EnderecoConectado"),
        0x00B1 => R.T("Eip.DadosConectados"),
        0x00B2 => R.T("Eip.DadosSemConexao"),
        0x8000 => "socket O→T",
        0x8001 => "socket T→O",
        _ => R.T("Eip.Desconhecido")
    };

    private static string ServiceName(byte service) => service switch
    {
        0x01 => "Get Attributes All",
        0x0A => "Multiple Service Packet",
        0x0E => "Get Attribute Single",
        0x10 => "Set Attribute Single",
        0x4C => "Read Tag",
        0x4D => "Write Tag",
        0x4E => "Forward Close",
        0x52 => "Read Tag Fragmented / Unconnected Send",
        0x53 => "Write Tag Fragmented",
        0x54 => "Forward Open",
        0x55 => R.T("Eip.GetInstanceAttributeListLista"),
        0x5B => "Large Forward Open",
        _ => R.F("Eip.Servico0x", service)
    };

    private static string ClassName(int classId) => classId switch
    {
        0x01 => "Identity",
        0x02 => "Message Router",
        0x06 => "Connection Manager",
        0x6B => "Symbol (tags)",
        0x6C => R.T("Eip.TemplateEstruturas"),
        0x8E => "Controller",
        _ => string.Empty
    };
}
