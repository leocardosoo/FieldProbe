using FieldProbe.App.Localization;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FieldProbe.App.Localization;

public enum AppLanguage
{
    Portuguese,
    English
}

/// <summary>
/// Textos da interface em português e inglês (Localization/Strings.resx e Strings.en.resx).
/// No XAML: <c>{l:T Chave}</c> (atualiza na hora ao trocar o idioma).
/// No C#: <c>Loc.T("Chave")</c> ou <c>Loc.F("Chave", arg0, arg1)</c> para textos com {0}, {1}...
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("FieldProbe.App.Localization.Strings", typeof(Loc).Assembly);

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private CultureInfo _culture = new("pt-BR");

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Disparado depois da troca (ViewModels recalculam textos montados em código).</summary>
    public static event EventHandler? LanguageChanged;

    public static AppLanguage Language { get; private set; } = AppLanguage.Portuguese;

    public static CultureInfo Culture => Instance._culture;

    /// <summary>Usado pelos bindings do XAML: Loc.Instance["Chave"].</summary>
    public string this[string key] => T(key);

    public static string T(string key) =>
        Resources.GetString(key, Instance._culture) ?? Resources.GetString(key, CultureInfo.InvariantCulture) ?? key;

    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);

    /// <summary>
    /// Texto guardado como valor (status, erro de um item): se for a tradução de uma destas chaves
    /// em qualquer idioma, devolve no idioma atual; senão devolve o próprio texto.
    /// </summary>
    public static string? Retranslate(string? text, params string[] keys)
    {
        if (text is null) return null;
        foreach (var key in keys)
        {
            foreach (var culture in new[] { new CultureInfo("pt-BR"), new CultureInfo("en") })
                if (Resources.GetString(key, culture) == text) return T(key);
        }
        return text;
    }

    /// <summary>O texto é a tradução (em qualquer idioma) de alguma destas chaves?</summary>
    public static bool IsTranslationOf(string? text, params string[] keys) =>
        text is not null && keys.Any(key => Retranslate(text, key) != text || T(key) == text);

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldProbe", "language.json");

    private sealed record LanguageSettings(AppLanguage Language);

    /// <summary>Na inicialização: idioma salvo ou, na primeira vez, o do Windows (português ou inglês).</summary>
    public static void Initialize()
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? AppLanguage.Portuguese : AppLanguage.English;
        try
        {
            if (File.Exists(SettingsPath))
                language = JsonSerializer.Deserialize<LanguageSettings>(File.ReadAllText(SettingsPath), JsonOptions)?.Language ?? language;
        }
        catch
        {
            // preferência corrompida: usa o idioma do Windows
        }
        Apply(language, save: false);
    }

    public static void Apply(AppLanguage language, bool save = true)
    {
        Language = language;
        Instance._culture = new CultureInfo(language == AppLanguage.English ? "en" : "pt-BR");
        FieldProbe.Core.Text.SetCulture(Instance._culture);
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(null, EventArgs.Empty);
        if (!save) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new LanguageSettings(language), JsonOptions));
        }
        catch
        {
            // preferência: falha ao salvar não atrapalha o uso
        }
    }
}
