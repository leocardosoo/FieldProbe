namespace FieldProbe.Core;

/// <summary>
/// Contract of every protocol driver. The UI only knows this contract.
/// </summary>
public interface IProtocolDriver : IAsyncDisposable
{
    string ProtocolName { get; }

    bool IsConnected { get; }

    DriverStatistics Statistics { get; }

    Task ConnectAsync(ConnectionSettings settings, CancellationToken ct = default);

    Task DisconnectAsync();

    /// <summary>With a null <paramref name="parent"/> returns the roots; otherwise, the node's children (on-demand loading).</summary>
    Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default);

    /// <summary>Never throws on a communication failure: returns Quality.Bad with the message.</summary>
    Task<TagValue> ReadAsync(TagAddress address, CancellationToken ct = default);

    /// <summary>Writes a value (text typed by the user or a typed value). Throws on failure.</summary>
    Task WriteAsync(TagAddress address, object value, CancellationToken ct = default);

    /// <summary>Monitors an address (polling or native notification). Disposing the result stops monitoring.</summary>
    IDisposable Subscribe(TagAddress address, int intervalMs, Action<TagValue> onValue);

    event EventHandler<RawFrame>? FrameLogged;

    event EventHandler<string>? StatusChanged;
}

/// <summary>Drivers that offer device diagnostics (identification, security, etc.).</summary>
public interface IDiagnosticsProvider
{
    Task<IReadOnlyList<DiagnosticItem>> RunDiagnosticsAsync(CancellationToken ct = default);
}

/// <summary>Register-based drivers (Modbus) that can read raw values for the type detector.</summary>
public interface IRegisterInspector
{
    Task<ushort[]> ReadRawRegistersAsync(string address, int count, CancellationToken ct = default);
}

/// <summary>Address block found by the search (e.g. DB10 with 6 bytes, or HR:100–149).</summary>
/// <param name="Area">Area ("DB", "HR", "IR", "CO", "DI").</param>
/// <param name="Start">S7: DB number · Modbus: first address (0-based offset).</param>
/// <param name="Count">S7: size in bytes · Modbus: number of addresses.</param>
/// <param name="Accessible">False when the block exists but refuses reads (e.g. optimized DB).</param>
public sealed record AddressBlock(string Area, int Start, int Count, string Title, string Detail, bool Accessible = true);

/// <summary>
/// Drivers without native browsing (S7 PUT/GET, Modbus) that can search which addresses exist on the device.
/// The search is always started by the user and done in batches, so as not to overload the device.
/// </summary>
public interface IAddressScanner
{
    /// <summary>Window title (e.g. "Find DBs").</summary>
    string AddressScanTitle { get; }

    /// <summary>Short explanation of what will be searched and the range format.</summary>
    string AddressScanHelp { get; }

    /// <summary>Suggested range (e.g. "1-1000" or "0-999").</summary>
    string DefaultScanRange { get; }

    Task ScanAddressesAsync(string range, IProgress<double>? progress, Action<AddressBlock> onFound, CancellationToken ct);

    /// <summary>Stores the chosen blocks in the connection options, so the tree shows only what exists.</summary>
    void ApplyScanResults(ConnectionSettings settings, IReadOnlyList<AddressBlock> selected);
}

/// <summary>Drivers where the user can remove folders from the tree (e.g. an S7 DB of no interest).</summary>
public interface IRemovableFolders
{
    bool CanRemoveFolder(string key);

    /// <summary>Removes the folder from the connection options (the tree is rebuilt right after).</summary>
    void RemoveFolder(ConnectionSettings settings, string key);
}
