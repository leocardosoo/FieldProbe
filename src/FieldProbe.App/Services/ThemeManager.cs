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
/// Application theme: swaps the palette (Themes/Palette.*.xaml) at runtime, remembers the user's choice
/// and follows the Windows title bar (dark in the dark theme).
/// </summary>
public static class ThemeManager
{
    private static ResourceDictionary? _palette;

    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    /// <summary>Raised after the change (controls drawn in code, such as the chart, redraw themselves).</summary>
    public static event EventHandler? ThemeChanged;

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldProbe", "theme.json");

    private sealed record ThemeSettings(AppTheme Theme);

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Called once at startup, before the first window opens.</summary>
    public static void Initialize(Application app)
    {
        // Every window that opens gets the title bar in the current theme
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
            // corrupted preference: back to the default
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
            // visual preference: a failure to save does not get in the way
        }
    }

    // ===================== Title bar (Windows 10 20H1+ / Windows 11) =====================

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
            // Older Windows: default title bar
        }
    }
}
