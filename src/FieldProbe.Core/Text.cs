using System.Globalization;
using System.Resources;

namespace FieldProbe.Core;

/// <summary>
/// Idioma dos textos gerados pelo Core e pelos drivers (rótulos de opções, diagnóstico, erros,
/// explicação de pacotes). O app define a cultura com <see cref="SetCulture"/> ao trocar o idioma.
/// Cada projeto tem o próprio Strings.resx (português) e Strings.en.resx (inglês).
/// </summary>
public static class Text
{
    public static CultureInfo Culture { get; private set; } = new("pt-BR");

    /// <summary>Disparado depois da troca: quem guarda textos montados (ex.: <see cref="DriverRegistry"/>) os recria.</summary>
    public static event EventHandler? CultureChanged;

    public static void SetCulture(CultureInfo culture)
    {
        Culture = culture;
        CultureChanged?.Invoke(null, EventArgs.Empty);
    }
}

/// <summary>Textos de um assembly (o Strings.resx dele), no idioma atual de <see cref="Text"/>.</summary>
public sealed class TextSource
{
    private readonly ResourceManager _resources;

    public TextSource(string baseName, System.Reflection.Assembly assembly) =>
        _resources = new ResourceManager(baseName, assembly);

    public string T(string key) =>
        _resources.GetString(key, Text.Culture) ?? _resources.GetString(key, CultureInfo.InvariantCulture) ?? key;

    public string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
