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
/// UI texts in Portuguese and English (Localization/Strings.resx and Strings.en.resx).
/// In XAML: <c>{l:T Key}</c> (updates immediately when the language changes).
/// In C#: <c>Loc.T("Key")</c> or <c>Loc.F("Key", arg0, arg1)</c> for texts with {0}, {1}...
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources =
        new("FieldProbe.App.Localization.Strings", typeof(Loc).Assembly);

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private CultureInfo _culture = new("pt-BR");

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the change (ViewModels recompute texts built in code).</summary>
    public static event EventHandler? LanguageChanged;

    public static AppLanguage Language { get; private set; } = AppLanguage.Portuguese;

    public static CultureInfo Culture => Instance._culture;

    /// <summary>Used by XAML bindings: Loc.Instance["Key"].</summary>
    public string this[string key] => T(key);

    public static string T(string key) =>
        Resources.GetString(key, Instance._culture) ?? Resources.GetString(key, CultureInfo.InvariantCulture) ?? key;

    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);

    /// <summary>
    /// Text stored as a value (status, an item's error): if it is the translation of one of these keys
    /// in any language, returns it in the current language; otherwise returns the text itself.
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

    /// <summary>Is the text the translation (in any language) of one of these keys?</summary>
    public static bool IsTranslationOf(string? text, params string[] keys) =>
        text is not null && keys.Any(key => Retranslate(text, key) != text || T(key) == text);

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldProbe", "language.json");

    private sealed record LanguageSettings(AppLanguage Language);

    /// <summary>At startup: the saved language or, the first time, the Windows one (Portuguese or English).</summary>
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
            // corrupted preference: use the Windows language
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
            // preference: a failure to save does not get in the way
        }
    }
}
