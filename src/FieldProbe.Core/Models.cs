namespace FieldProbe.Core;

/// <summary>Data types. <see cref="Auto"/> lets the driver decide (native OPC UA type, tag type, payload...).</summary>
public enum DataType
{
    Auto,
    Bool,
    Byte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    Float32,
    Float64,
    String
}

/// <summary>
/// Byte order for 32/64-bit values in 16-bit registers (Modbus).
/// ABCD = big-endian, CDAB = word swap, BADC = byte swap, DCBA = little-endian.
/// </summary>
public enum ByteOrder
{
    ABCD,
    CDAB,
    BADC,
    DCBA
}

public enum Quality
{
    Good,
    Bad,
    Uncertain
}

public enum FrameDirection
{
    Tx,
    Rx,
    Info
}

/// <summary>Configuration of a connection. Protocol-specific options live in <see cref="Options"/>.</summary>
public sealed class ConnectionSettings
{
    public string Name { get; set; } = "Device";
    public string Protocol { get; set; } = string.Empty;

    /// <summary>IP, hostname, endpoint URL (OPC UA) or COM port (serial), depending on the protocol.</summary>
    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; }
    public int TimeoutMs { get; set; } = 3000;
    public Dictionary<string, string> Options { get; set; } = new();

    public string GetOption(string key, string defaultValue) =>
        Options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : defaultValue;

    public int GetIntOption(string key, int defaultValue) =>
        int.TryParse(GetOption(key, string.Empty), out var value) ? value : defaultValue;

    public bool GetBoolOption(string key, bool defaultValue)
    {
        var text = GetOption(key, string.Empty);
        return text.Length == 0 ? defaultValue : text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";
    }

    public ConnectionSettings Clone() => new()
    {
        Name = Name,
        Protocol = Protocol,
        Host = Host,
        Port = Port,
        TimeoutMs = TimeoutMs,
        Options = new Dictionary<string, string>(Options)
    };
}

/// <summary>Address of a variable. The format of <see cref="Address"/> depends on the protocol.</summary>
/// <param name="Length">Strings: number of characters/registers.</param>
public sealed record TagAddress(
    string Address,
    DataType DataType = DataType.Auto,
    ByteOrder ByteOrder = ByteOrder.ABCD,
    int Length = 1);

public sealed record TagValue(
    TagAddress Address,
    object? Value,
    Quality Quality,
    DateTime Timestamp,
    TimeSpan Latency,
    string? Error = null,
    string? TypeName = null,
    bool DeviceFault = false);

/// <summary>Browse tree node.</summary>
public sealed class TagNode
{
    public TagNode(string name, TagAddress? address = null)
    {
        Name = name;
        Address = address;
    }

    public string Name { get; }

    /// <summary>Address when the node is a readable variable. Null for folders.</summary>
    public TagAddress? Address { get; }

    /// <summary>Driver's internal identifier (NodeId in OPC UA, path in MQTT...).</summary>
    public string? Key { get; init; }

    public string? Description { get; init; }

    /// <summary>Secondary text shown in gray next to the name (e.g. "DB1.DBD4 · Float32").</summary>
    public string? Subtitle { get; init; }

    /// <summary>
    /// Folder that accepts variables created by the user ("+" button), for protocols without symbol browsing
    /// (S7 DB, Modbus area). The value identifies the folder: "DB1", "M", "HR"...
    /// </summary>
    public string? CustomFolder { get; init; }

    /// <summary>Suggested address when creating a variable in this folder (e.g. "DB1.DBD0").</summary>
    public string? AddressHint { get; init; }

    /// <summary>Variable created by the user (can be edited or removed).</summary>
    public bool IsCustom { get; init; }

    /// <summary>True when the children have not been loaded yet and must be fetched with BrowseAsync(node).</summary>
    public bool HasLazyChildren { get; init; }

    public bool IsFolder => Address is null;

    public List<TagNode> Children { get; } = new();
}

/// <summary>Communication frame/trace for the log. Data is empty when the library does not expose raw bytes.</summary>
public sealed record RawFrame(DateTime Timestamp, FrameDirection Direction, byte[] Data, string? Description = null)
{
    private const int MaxHexBytes = 512;

    public string Hex => Data.Length == 0
        ? string.Empty
        : string.Join(" ", Data.Take(MaxHexBytes).Select(b => b.ToString("X2"))) + (Data.Length > MaxHexBytes ? $" ... (+{Data.Length - MaxHexBytes} bytes)" : string.Empty);
}

/// <summary>Diagnostics result (device identification, security, etc.).</summary>
public sealed record DiagnosticItem(string Category, string Message, DiagnosticSeverity Severity = DiagnosticSeverity.Info);

public enum DiagnosticSeverity
{
    Info,
    Ok,
    Warning,
    Critical
}
