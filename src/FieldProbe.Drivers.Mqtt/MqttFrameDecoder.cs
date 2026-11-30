using System.Text;
using FieldProbe.Core;

namespace FieldProbe.Drivers.Mqtt;

/// <summary>Explica byte a byte um pacote MQTT 3.1.1: cabeçalho fixo, cabeçalho variável e payload.</summary>
public static class MqttFrameDecoder
{
    private static readonly string[] Types =
    {
        "reservado", "CONNECT", "CONNACK", "PUBLISH", "PUBACK", "PUBREC", "PUBREL", "PUBCOMP",
        "SUBSCRIBE", "SUBACK", "UNSUBSCRIBE", "UNSUBACK", "PINGREQ", "PINGRESP", "DISCONNECT", "AUTH"
    };

    public static DecodedFrame Decode(byte[] data) => FrameDecoding.Run("MQTT 3.1.1", data, c =>
    {
        c.Layer(R.T("Mqtt.MQTTCabecalhoFixo"));
        var header = c.PeekU8();
        var type = header >> 4;
        var qos = (header >> 1) & 0x03;
        var flags = type == 3
            ? $"DUP={(header >> 3) & 1}, QoS={qos}, RETAIN={header & 1}"
            : $"flags 0x{header & 0x0F:X}";
        c.Field(1, R.T("Mqtt2.TipoEFlags"), $"0x{header:X2} = {Types[type]} · {flags}",
            type == 3 ? R.T("Mqtt.QoS0NoMaximoUma") : string.Empty);

        // Comprimento restante: inteiro de tamanho variável (1 a 4 bytes, 7 bits por byte)
        var start = c.Position;
        var remaining = 0;
        var multiplier = 1;
        byte digit;
        do
        {
            digit = c.Data[c.Position++];
            remaining += (digit & 0x7F) * multiplier;
            multiplier *= 128;
        } while ((digit & 0x80) != 0 && c.Position - start < 4);
        c.AddAt(start, c.Position - start, R.T("Mqtt2.ComprimentoRestante"), $"{remaining} bytes", R.T("Mqtt.CodificadoEm1A4"));
        if (remaining != c.Length - c.Position) c.Warn(R.F("Mqtt.OCabecalhoDizBytesMas", remaining, c.Length - c.Position));

        switch (type)
        {
            case 1:
                DecodeConnect(c);
                break;
            case 2:
            {
                c.Layer("CONNACK");
                var session = c.U8("Flags", f => (f & 1) != 0 ? R.T("Mqtt.SessaoJaExistiaNoBroker") : R.T("Mqtt.SessaoNova"));
                var code = c.U8(R.T("Mqtt.CodigoDeRetorno"), r => r switch
                {
                    0 => R.T("Mqtt.0ConexaoAceita"),
                    1 => R.T("Mqtt.1VersaoDoProtocoloNao"),
                    2 => R.T("Mqtt2.2ClientIDRecusado"),
                    3 => R.T("Mqtt.3BrokerIndisponivel"),
                    4 => R.T("Mqtt.4UsuarioOuSenhaIncorretos"),
                    5 => R.T("Mqtt.5NaoAutorizado"),
                    _ => r.ToString()
                });
                if (code != 0) c.Warn(R.T("Mqtt.OBrokerRecusouAConexao"));
                c.Frame.Summary = code == 0 ? R.F("Mqtt.CONNACKConexaoAceita", ((session & 1) != 0 ? R.T("Mqtt.SessaoExistente") : string.Empty)) : R.F("Mqtt.CONNACKRecusadaCodigo", code);
                break;
            }
            case 3:
            {
                c.Layer("PUBLISH");
                var topicLength = c.U16BE(R.T("Mqtt.TamanhoDoTopico"), v => $"{v} bytes");
                var topic = Utf8(c, topicLength, R.T("Mqtt.Topico"));
                if (qos > 0) c.U16BE("Packet ID", v => v.ToString(), R.T("Mqtt.UsadoParaConfirmarAEntrega"));
                var payload = c.Data.AsSpan(c.Position).ToArray();
                if (payload.Length > 0) c.Bytes(payload.Length, "Payload", Preview(payload), $"{payload.Length} bytes");
                c.Frame.Summary = $"PUBLISH · {topic} · QoS {qos}{((header & 1) != 0 ? " · retain" : string.Empty)} · {payload.Length} bytes";
                break;
            }
            case 4 or 5 or 6 or 7 or 11:
                c.Layer(Types[type]);
                var id = c.U16BE("Packet ID", v => v.ToString(), R.T("Mqtt.ConfirmaOPacoteComEste"));
                c.Frame.Summary = R.F("Mqtt2.Pacote", Types[type], id);
                break;
            case 8:
            {
                c.Layer("SUBSCRIBE");
                c.U16BE("Packet ID", v => v.ToString());
                var topics = new List<string>();
                while (c.Remaining >= 3)
                {
                    var length = c.U16BE(R.T("Mqtt.TamanhoDoFiltro"), v => $"{v} bytes", level: 1);
                    var filter = Utf8(c, length, R.T("Mqtt.FiltroDeTopico"), 1);
                    c.U8(R.T("Mqtt.QoSPedido"), q => q.ToString(), level: 1);
                    topics.Add(filter);
                }
                c.Frame.Summary = $"SUBSCRIBE · {string.Join(", ", topics)}";
                break;
            }
            case 9:
            {
                c.Layer("SUBACK");
                c.U16BE("Packet ID", v => v.ToString());
                var refused = 0;
                while (c.Remaining > 0)
                {
                    var r = c.U8(R.T("Mqtt2.Resultado"), v => v == 0x80 ? R.T("Mqtt.0x80InscricaoRecusada") : R.F("Mqtt2.QoSConcedido", v), level: 1);
                    if (r == 0x80) refused++;
                }
                if (refused > 0) c.Warn(R.F("Mqtt.InscricaoOesRecusadaSPelo", refused));
                c.Frame.Summary = refused > 0 ? R.F("Mqtt2.SUBACKRecusadaS", refused) : R.T("Mqtt.SUBACKInscricaoAceita");
                break;
            }
            case 10:
                c.Layer("UNSUBSCRIBE");
                c.U16BE("Packet ID", v => v.ToString());
                while (c.Remaining >= 2)
                {
                    var length = c.U16BE(R.T("Mqtt.TamanhoDoFiltro"), v => $"{v} bytes", level: 1);
                    Utf8(c, length, R.T("Mqtt.FiltroDeTopico"), 1);
                }
                c.Frame.Summary = "UNSUBSCRIBE";
                break;
            case 12:
                c.Frame.Summary = R.T("Mqtt.PINGREQAindaEstouAquiMantem");
                break;
            case 13:
                c.Frame.Summary = R.T("Mqtt.PINGRESPOBrokerRespondeuAo");
                break;
            case 14:
                c.Frame.Summary = R.T("Mqtt.DISCONNECTDesconexaoNormal");
                break;
            default:
                c.Rest(R.T("Mqtt2.Dados"));
                c.Frame.Summary = Types[type];
                break;
        }
    });

    private static void DecodeConnect(FrameCursor c)
    {
        c.Layer(R.T("Mqtt.CONNECTCabecalhoVariavel"));
        var nameLength = c.U16BE(R.T("Mqtt.TamanhoDoNomeDoProtocolo"), v => $"{v} bytes");
        Utf8(c, nameLength, R.T("Mqtt2.NomeDoProtocolo"));
        c.U8(R.T("Mqtt.NivelDoProtocolo"), v => v switch { 4 => "4 (MQTT 3.1.1)", 5 => "5 (MQTT 5)", 3 => "3 (MQTT 3.1)", _ => v.ToString() });
        var flags = c.U8(R.T("Mqtt.FlagsDeConexao"), f =>
        {
            var parts = new List<string>();
            if ((f & 0x80) != 0) parts.Add(R.T("Mqtt.Usuario2"));
            if ((f & 0x40) != 0) parts.Add("senha");
            if ((f & 0x04) != 0) parts.Add($"last will (QoS {(f >> 3) & 3}{((f & 0x20) != 0 ? ", retain" : string.Empty)})");
            if ((f & 0x02) != 0) parts.Add(R.T("Mqtt.SessaoLimpa"));
            return $"0x{f:X2} ({(parts.Count == 0 ? "nenhuma" : string.Join(", ", parts))})";
        });
        c.U16BE("Keep alive", v => $"{v} s", R.T("Mqtt2.SeNadaForEnviadoNesse"));

        c.Layer("CONNECT · payload");
        var idLength = c.U16BE(R.T("Mqtt.TamanhoDoClientID"), v => $"{v} bytes");
        var clientId = Utf8(c, idLength, "Client ID", 0, R.T("Mqtt.IdentificaOClienteNoBroker"));
        if ((flags & 0x04) != 0 && c.Remaining >= 2)
        {
            var willTopic = c.U16BE(R.T("Mqtt.TamanhoDoTopicoDoLast"), v => $"{v} bytes");
            Utf8(c, willTopic, R.T("Mqtt.TopicoDoLastWill"));
            var willLength = c.U16BE(R.T("Mqtt.TamanhoDaMensagemDoLast"), v => $"{v} bytes");
            c.Bytes(Math.Min(willLength, c.Remaining), R.T("Mqtt2.MensagemDoLastWill"));
        }
        var user = string.Empty;
        if ((flags & 0x80) != 0 && c.Remaining >= 2)
        {
            var userLength = c.U16BE(R.T("Mqtt.TamanhoDoUsuario"), v => $"{v} bytes");
            user = Utf8(c, userLength, R.T("Mqtt.Usuario"));
        }
        if ((flags & 0x40) != 0 && c.Remaining >= 2)
        {
            var passwordLength = c.U16BE(R.T("Mqtt.TamanhoDaSenha"), v => $"{v} bytes");
            c.Field(Math.Min(passwordLength, c.Remaining), R.T("Mqtt2.Senha"), new string('•', Math.Min((int)passwordLength, 12)),
                R.T("Mqtt.OMQTTSemTLSEnvia"));
            c.Warn(R.T("Mqtt.EsteCONNECTLevaUsuarioE"));
        }
        c.Frame.Summary = $"CONNECT · Client ID \"{clientId}\"{(user.Length > 0 ? R.F("Mqtt.Usuario3", user) : string.Empty)}";
    }

    private static string Utf8(FrameCursor c, int length, string name, int level = 0, string note = "")
    {
        var count = Math.Min(length, c.Remaining);
        var text = Encoding.UTF8.GetString(c.Data, c.Position, count);
        c.Field(count, name, $"\"{text}\"", note, level);
        return text;
    }

    private static string Preview(byte[] payload)
    {
        var shown = payload.AsSpan(0, Math.Min(payload.Length, 120));
        var printable = shown.ToArray().All(b => b is >= 0x20 and < 0x7F or 0x0A or 0x0D or 0x09);
        if (!printable) return FrameCursor.HexOf(payload, 32);
        var text = Encoding.UTF8.GetString(shown).Replace("\r", " ").Replace("\n", " ");
        return $"\"{text}{(payload.Length > 120 ? "…" : string.Empty)}\"";
    }
}
