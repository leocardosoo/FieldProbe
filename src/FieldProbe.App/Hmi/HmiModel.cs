using FieldProbe.App.Localization;
using FieldProbe.Core;

namespace FieldProbe.App.Hmi;

/// <summary>Test screen (HMI) element types.</summary>
public enum HmiKind
{
    Texto,
    Lampada,
    Botao,
    Valor,
    Setpoint,
    Barra,

    // Industrial symbols (drawn and animated)
    Motor,
    Bomba,
    Valvula,
    Tanque,
    Esteira,
    Sinaleiro,

    // Supervision elements
    Tubo,
    Estados,
    Medidor,
    Tendencia,
    Painel,
    Imagem
}

/// <summary>When the element blinks in Run mode.</summary>
public enum HmiBlink
{
    Nunca,
    EmAlarme,
    QuandoLigado
}

/// <summary>Condition for the element to appear in Run mode.</summary>
public enum HmiVisibleWhen
{
    Sempre,
    BitLigado,
    BitDesligado
}

/// <summary>Screen style.</summary>
public enum HmiTheme
{
    /// <summary>Light, modern (rounded white cards).</summary>
    Claro,

    /// <summary>SCADA/WinCC style: industrial gray background, square panels, white value fields and Arial font.</summary>
    WinCC,

    /// <summary>
    /// High Performance HMI (ISA-101): everything in shades of gray, with color only on what is abnormal (alarm, fault),
    /// so the operator spots the problem at a glance.
    /// </summary>
    AltoDesempenho
}

/// <summary>How the background image fills the screen.</summary>
public enum HmiImageFit
{
    Ajustar,
    Esticar,
    Original
}

/// <summary>What the button does when clicked.</summary>
public enum HmiButtonMode
{
    /// <summary>Toggles the bit (turns it on if off and vice versa).</summary>
    Alternar,

    /// <summary>On while pressed and off when released (momentary button).</summary>
    Pulso,

    /// <summary>Escreve 1 / true.</summary>
    Ligar,

    /// <summary>Escreve 0 / false.</summary>
    Desligar,

    /// <summary>Writes a fixed value (e.g. recipe 3).</summary>
    EscreverValor,

    /// <summary>Navigates to another screen (writes nothing).</summary>
    IrParaTela,

    /// <summary>Goes back to the previous screen (writes nothing).</summary>
    Voltar
}

/// <summary>A test screen saved in the project (.fpx).</summary>
public sealed class HmiScreenData
{
    public string Name { get; set; } = Loc.F("Hmi.ScreenName", 1);
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public HmiTheme Theme { get; set; } = HmiTheme.Claro;

    /// <summary>Background image (PNG/JPG) stored inside the project as Base64, so the .fpx works on another PC.</summary>
    public string? BackgroundImage { get; set; }
    public HmiImageFit BackgroundFit { get; set; } = HmiImageFit.Ajustar;
    public List<HmiElementData> Elements { get; set; } = new();
}

/// <summary>A screen element, with position, appearance and the variable bound to it.</summary>
public sealed class HmiElementData
{
    public HmiKind Kind { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 160;
    public double Height { get; set; } = 80;
    public string Text { get; set; } = string.Empty;
    public double FontSize { get; set; } = 14;

    // Bound variable
    public string ConnectionName { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public DataType DataType { get; set; } = DataType.Auto;
    public ByteOrder ByteOrder { get; set; } = ByteOrder.ABCD;
    public int Length { get; set; } = 1;

    /// <summary>Stack light: addresses of the yellow and red lights (the green one uses <see cref="Address"/>).</summary>
    public string Address2 { get; set; } = string.Empty;
    public string Address3 { get; set; } = string.Empty;

    /// <summary>
    /// Bound to a Data Access View item (same connection + address): uses the item's scaled value, unit
    /// and alarm instead of its own settings.
    /// </summary>
    public bool LinkToItem { get; set; }

    /// <summary>Name of the bound item (to find the right one when two items share an address).</summary>
    public string LinkedItemName { get; set; } = string.Empty;

    /// <summary>Navigation button: name of the target screen.</summary>
    public string TargetScreen { get; set; } = string.Empty;

    // Appearance and behavior
    public string Unit { get; set; } = string.Empty;
    public int Decimals { get; set; } = 1;
    public double Min { get; set; }
    public double Max { get; set; } = 100;
    public double? AlarmHigh { get; set; }
    public double? AlarmLow { get; set; }
    public string OnColor { get; set; } = "Verde";
    public string OffColor { get; set; } = "Cinza";
    public HmiButtonMode ButtonMode { get; set; } = HmiButtonMode.Alternar;
    public string WriteValue { get; set; } = "1";

    // Supervision elements
    /// <summary>Pipe: flow in the opposite direction (right→left / bottom→top).</summary>
    public bool FlowReverse { get; set; }

    /// <summary>State indicator: one line per state, "value = text = color" (e.g. "3 = Fault = Red").</summary>
    public string States { get; set; } = Loc.T("Hmi.DefaultStates");

    /// <summary>Image of the "Image" element (PNG/JPG in Base64, stored in the project).</summary>
    public string? ImageData { get; set; }

    // Comportamento
    public bool Locked { get; set; }
    public HmiBlink Blink { get; set; } = HmiBlink.Nunca;
    public HmiVisibleWhen VisibleWhen { get; set; } = HmiVisibleWhen.Sempre;

    /// <summary>Bit that controls visibility (on the element's connection).</summary>
    public string VisibilityAddress { get; set; } = string.Empty;

    /// <summary>Clicking in Run mode opens the details window (faceplate).</summary>
    public bool Faceplate { get; set; }

    public HmiElementData Clone() => (HmiElementData)MemberwiseClone();
}

/// <summary>Named colors (easy to pick and saved as text in the project).</summary>
public static class HmiColors
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["Verde"] = "#1A7F37",
        ["Vermelho"] = "#CF222E",
        ["Amarelo"] = "#D4A72C",
        ["Laranja"] = "#E36209",
        ["Azul"] = "#0F6CBD",
        ["Roxo"] = "#8250DF",
        ["Cinza"] = "#AFB8C1",
        ["Preto"] = "#1F2328",
        ["Branco"] = "#FFFFFF"
    };

    /// <summary>English names accepted in the state indicator (the project saves the Portuguese names).</summary>
    private static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Green"] = "Verde", ["Red"] = "Vermelho", ["Yellow"] = "Amarelo", ["Orange"] = "Laranja", ["Blue"] = "Azul",
        ["Purple"] = "Roxo", ["Gray"] = "Cinza", ["Grey"] = "Cinza", ["Black"] = "Preto", ["White"] = "Branco"
    };

    public static string Hex(string name) =>
        All.TryGetValue(name, out var hex) ? hex
        : English.TryGetValue(name, out var pt) && All.TryGetValue(pt, out var hexPt) ? hexPt
        : "#AFB8C1";
}
