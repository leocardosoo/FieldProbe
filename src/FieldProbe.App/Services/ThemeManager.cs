using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;

namespace FieldProbe.App.Services;

public enum AppTheme
{
    Dark,
    Light
}

/// <summary>
/// Tema da aplicação: troca a paleta (Themes/Palette.*.xaml) em tempo real, lembra a escolha do usuário
/// e acompanha a barra de título do Windows (escura no tema escuro).
/// </summary>
public static class ThemeManager
{
    private static ResourceDictionary? _palette;

    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    /// <summary>Disparado depois da troca (controles desenhados em código, como o gráfico, se redesenham).</summary>
    public static event EventHandler? ThemeChanged;

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldProbe", "theme.json");

    private sealed record ThemeSettings(AppTheme Theme);

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Chamado uma vez na inicialização, antes de abrir a primeira janela.</summary>
    public static void Initialize(Application app)
    {
        // Toda janela que abrir recebe a barra de título no tema atual
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => ApplyTitleBar((Window)sender)));

        _palette = app.Resources.MergedDictionaries.FirstOrDefault(d =>
            d.Source?.OriginalString.Contains("Palette.", StringComparison.OrdinalIgnoreCase) == true);

        Apply(LoadSaved(), save: false);
    }

    public static void Toggle() => Apply(Current == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);

    public static void Apply(AppTheme theme, bool save = true)
    {
        var app = Application.Current;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/FieldProbe;component/Themes/Palette.{theme}.xaml", UriKind.Absolute)
        };

        var dictionaries = app.Resources.MergedDictionaries;
        var index = _palette is null ? -1 : dictionaries.IndexOf(_palette);
        if (index >= 0) dictionaries[index] = palette;
        else dictionaries.Insert(0, palette);
        _palette = palette;

        Current = theme;
        foreach (Window window in app.Windows) ApplyTitleBar(window);
        if (save) Save(theme);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    private static AppTheme LoadSaved()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<ThemeSettings>(File.ReadAllText(SettingsPath), JsonOptions)?.Theme ?? AppTheme.Dark;
        }
        catch
        {
            // preferência corrompida: volta ao padrão
        }
        return AppTheme.Dark;
    }

    private static void Save(AppTheme theme)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new ThemeSettings(theme), JsonOptions));
        }
        catch
        {
            // preferência visual: falha ao salvar não atrapalha o uso
        }
    }

    // ===================== Barra de título (Windows 10 20H1+ / Windows 11) =====================

    private const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        try
        {
            var dark = Current == AppTheme.Dark ? 1 : 0;
            DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch
        {
            // Windows antigo: barra de título padrão
        }
    }
}
