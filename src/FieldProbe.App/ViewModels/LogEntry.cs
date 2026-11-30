using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

public sealed record LogEntry(DateTime Timestamp, string Source, string Kind, string Message, string Hex = "",
    byte[]? Data = null, IFrameDecoder? Decoder = null)
{
    public string Time => Timestamp.ToString("HH:mm:ss.fff");

    /// <summary>
    /// Tipo para exibir, no idioma atual. <see cref="Kind"/> continua sendo o código interno
    /// (ERRO, AVISO, ALARME...) usado pelo filtro e pelas cores.
    /// </summary>
    public string KindText => Kind switch
    {
        "ERRO" => Localization.Loc.T("Log.Kind.Error"),
        "AVISO" => Localization.Loc.T("Log.Kind.Warning"),
        "ALARME" => Localization.Loc.T("Log.Kind.Alarm"),
        _ => Kind
    };

    public bool IsTraffic => Kind is "TX" or "RX" or "TRACE";

    public string Text => Hex.Length == 0 ? Message : $"{Message}    [{Hex}]";

    /// <summary>Pacote TX/RX com bytes e um driver que sabe explicá-lo (duplo clique abre o decodificador).</summary>
    public bool CanDecode => Data is { Length: > 0 } && Decoder is not null && Kind is "TX" or "RX";

    public FrameDirection Direction => Kind == "TX" ? FrameDirection.Tx : FrameDirection.Rx;
}
