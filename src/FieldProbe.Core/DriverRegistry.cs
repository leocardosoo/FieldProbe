namespace FieldProbe.Core;

/// <summary>Catalog of available protocols (registered at app startup).</summary>
public static class DriverRegistry
{
    private static readonly List<Func<IEnumerable<DriverInfo>>> Providers = new();
    private static readonly List<DriverInfo> Items = new();

    static DriverRegistry() => Text.CultureChanged += (_, _) => Reload();

    /// <summary>
    /// Registers who provides a protocol's metadata. The provider is called again on every language
    /// change, so labels, help texts and descriptions come in the current language.
    /// </summary>
    public static void Register(Func<IEnumerable<DriverInfo>> provider)
    {
        Providers.Add(provider);
        Reload();
    }

    public static void Register(Func<DriverInfo> provider) => Register(() => new[] { provider() });

    private static void Reload()
    {
        Items.Clear();
        foreach (var info in Providers.SelectMany(p => p()))
        {
            Items.RemoveAll(i => i.Protocol.Equals(info.Protocol, StringComparison.OrdinalIgnoreCase));
            Items.Add(info);
        }
    }

    public static IReadOnlyList<DriverInfo> All => Items;

    public static IReadOnlyList<string> Protocols => Items.Select(i => i.Protocol).ToList();

    public static DriverInfo? Find(string protocol) =>
        Items.FirstOrDefault(i => i.Protocol.Equals(protocol, StringComparison.OrdinalIgnoreCase));

    public static DriverInfo Get(string protocol) =>
        Find(protocol) ?? throw new NotSupportedException(R.F("Core.ProtocolNotAvailable", protocol));

    public static IProtocolDriver Create(string protocol) => Get(protocol).Factory();
}
