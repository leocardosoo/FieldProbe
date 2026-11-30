using FieldProbe.Core;

namespace FieldProbe.Drivers.Modbus;

/// <summary>Textos deste projeto (Strings.resx / Strings.en.resx) no idioma atual.</summary>
internal static class R
{
    private static readonly TextSource Source = new("FieldProbe.Drivers.Modbus.Strings", typeof(R).Assembly);

    public static string T(string key) => Source.T(key);

    public static string F(string key, params object?[] args) => Source.F(key, args);
}
