using FieldProbe.Core;

namespace FieldProbe.Drivers.Mitsubishi;

/// <summary>This project's texts (Strings.resx / Strings.en.resx) in the current language.</summary>
internal static class R
{
    private static readonly TextSource Source = new("FieldProbe.Drivers.Mitsubishi.Strings", typeof(R).Assembly);

    public static string T(string key) => Source.T(key);

    public static string F(string key, params object?[] args) => Source.F(key, args);
}
