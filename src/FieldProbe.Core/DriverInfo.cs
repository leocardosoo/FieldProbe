namespace FieldProbe.Core;

public enum OptionKind
{
    Text,
    Number,
    Password,
    Choice,
    Bool
}

/// <summary>Describes a protocol-specific configuration field (generates the connection form).</summary>
public sealed record DriverOption(
    string Key,
    string Label,
    OptionKind Kind,
    string DefaultValue,
    IReadOnlyList<string>? Choices = null,
    string? Help = null);

/// <summary>Protocol metadata: how to create the driver and how to configure the connection.</summary>
public sealed class DriverInfo
{
    public required string Protocol { get; init; }
    public required Func<IProtocolDriver> Factory { get; init; }
    public string Category { get; init; } = R.T("Core.Outros");
    public string Description { get; init; } = string.Empty;
    public string HostLabel { get; init; } = R.T("Core.EnderecoIP");
    public string DefaultHost { get; init; } = "127.0.0.1";
    public bool UsesPort { get; init; } = true;
    public int DefaultPort { get; init; }
    public string AddressHelp { get; init; } = string.Empty;
    public string AddressExample { get; init; } = string.Empty;
    public DataType DefaultDataType { get; init; } = DataType.Auto;

    /// <summary>Whether the byte order (ABCD/CDAB...) makes sense for this protocol.</summary>
    public bool SupportsByteOrder { get; init; }

    public IReadOnlyList<DriverOption> Options { get; init; } = Array.Empty<DriverOption>();
}
