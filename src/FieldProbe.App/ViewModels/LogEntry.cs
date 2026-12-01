using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

public sealed record LogEntry(DateTime Timestamp, string Source, string Kind, string Message, string Hex = "",
    byte[]? Data = null, IFrameDecoder? Decoder = null)
{
    public string Time => Timestamp.ToString("HH:mm:ss.fff");

    /// <summary>
    /// Type to display, in the current language. <see cref="Kind"/> remains the internal code
    /// (ERRO, AVISO, ALARME...) used by the filter and the colors.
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

    /// <summary>TX/RX packet with bytes and a driver that can explain it (double-click opens the decoder).</summary>
    public bool CanDecode => Data is { Length: > 0 } && Decoder is not null && Kind is "TX" or "RX";

    public FrameDirection Direction => Kind == "TX" ? FrameDirection.Tx : FrameDirection.Rx;
}
