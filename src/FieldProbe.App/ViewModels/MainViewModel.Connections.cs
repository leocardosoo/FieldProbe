using FieldProbe.App.Localization;
using FieldProbe.App.Services;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

// Connections: create, edit, connect, diagnose and remove.

public sealed partial class MainViewModel
{
    // ===================== Connections =====================

    private bool NameInUse(string name) => Connections.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private void NewConnection()
    {
        var settings = DialogService.EditConnection(null, NameInUse, Connections.Count);
        if (settings is null) return;

        var connection = CreateConnection(settings);
        SelectedTreeItem = connection;
        ManualAddress = connection.Info.AddressExample;
        ManualDataType = connection.Info.DefaultDataType;
        IsDirty = true;
        AddLog(settings.Name, "INFO", Loc.F("Conn.Created", settings.Protocol, connection.Endpoint));
    }

    private void EditConnection()
    {
        var connection = SelectedConnection!;
        var settings = DialogService.EditConnection(connection.Settings.Clone(), NameInUse, Connections.Count);
        if (settings is null) return;

        if (!settings.Protocol.Equals(connection.Protocol, StringComparison.OrdinalIgnoreCase))
        {
            // Protocol changed: recreates the connection (it is a different driver); monitored items are discarded.
            foreach (var item in WatchItems.Where(w => w.Connection == connection).ToList()) RemoveWatchItem(item);
            Connections.Remove(connection);
            SelectedTreeItem = CreateConnection(settings);
        }
        else
        {
            connection.UpdateSettings(settings);
        }

        IsDirty = true;
        AddLog(settings.Name, "INFO", Loc.T("Conn.Edited"));
    }

    private ConnectionViewModel CreateConnection(ConnectionSettings settings)
    {
        var connection = new ConnectionViewModel(settings);

        connection.Driver.StatusChanged += (_, message) => AddLog(connection.Name, "STATUS", message);
        connection.Driver.FrameLogged += (_, frame) =>
        {
            if (!Logs.CaptureTraffic) return;
            var kind = frame.Direction switch
            {
                FrameDirection.Tx => "TX",
                FrameDirection.Rx => "RX",
                _ => "TRACE"
            };
            Logs.Enqueue(new LogEntry(frame.Timestamp, connection.Name, kind, frame.Description ?? string.Empty, frame.Hex,
                frame.Data.Length > 0 ? frame.Data : null, connection.Driver as IFrameDecoder));
        };

        connection.Opened += (_, _) =>
        {
            foreach (var item in WatchItems.Where(w => w.Connection == connection)) item.Start();
            OnPropertyChanged(nameof(Summary));
        };
        connection.Closing += (_, _) =>
        {
            foreach (var item in WatchItems.Where(w => w.Connection == connection)) item.Stop();
        };

        Connections.Add(connection);
        OnPropertyChanged(nameof(Summary));
        return connection;
    }

    private async Task ConnectAsync()
    {
        var connection = SelectedConnection!;
        StatusText = Loc.F("Conn.Connecting", connection.Name);
        await connection.ConnectAsync();
        StatusText = Loc.F("Conn.Connected", connection.Name);
        OnPropertyChanged(nameof(Summary));
    }

    private async Task ConnectAllAsync()
    {
        foreach (var connection in Connections.Where(c => !c.IsOpen).ToList())
        {
            try
            {
                await connection.ConnectAsync();
            }
            catch (Exception ex)
            {
                AddLog(connection.Name, "ERRO", Loc.F("Conn.ConnectFailed", ErrorText.Of(ex)));
            }
        }
        OnPropertyChanged(nameof(Summary));
    }

    private async Task DisconnectAsync()
    {
        var connection = SelectedConnection!;
        await connection.DisconnectAsync();
        StatusText = Loc.F("Conn.Disconnected", connection.Name);
        OnPropertyChanged(nameof(Summary));
    }

    private async Task RefreshAsync()
    {
        var connection = SelectedConnection!;
        await connection.RefreshAsync();
        StatusText = Loc.F("Conn.TreeRefreshed", connection.Name);
    }

    private async Task ScanAddressesAsync()
    {
        var connection = SelectedConnection!;
        if (connection.Driver is not IAddressScanner scanner) return;

        var selected = DialogService.ScanAddresses(scanner, connection.Name);
        if (selected is null) return;

        scanner.ApplyScanResults(connection.Settings, selected);
        IsDirty = true;
        await connection.RefreshAsync();
        AddLog(connection.Name, "INFO", Loc.F("Conn.TreeBlocks", scanner.AddressScanTitle, selected.Count));
        StatusText = Loc.F("Conn.TreeSearch", connection.Name);
    }

    private async Task DiagnosticsAsync()
    {
        var connection = SelectedConnection!;
        if (connection.Driver is not IDiagnosticsProvider provider) return;

        StatusText = Loc.F("Conn.Diagnosing", connection.Name);
        var items = await provider.RunDiagnosticsAsync();
        foreach (var item in items)
            AddLog(connection.Name, item.Severity is DiagnosticSeverity.Critical or DiagnosticSeverity.Warning ? "AVISO" : "DIAG", $"[{item.Category}] {item.Message}");

        DialogService.ShowDiagnostics(Loc.F("Conn.DiagTitle", connection.Name, connection.Protocol), items);
        StatusText = Loc.F("Conn.DiagDone", connection.Name);
    }

    private async Task RemoveConnectionAsync()
    {
        var connection = SelectedConnection!;
        var items = WatchItems.Count(w => w.Connection == connection);
        if (!DialogService.Confirm(items > 0 ? Loc.F("Conn.RemoveConfirmItems", connection.Name, items) : Loc.F("Conn.RemoveConfirm", connection.Name)))
            return;

        if (connection.IsOpen) await connection.DisconnectAsync();
        foreach (var item in WatchItems.Where(w => w.Connection == connection).ToList()) RemoveWatchItem(item);

        Connections.Remove(connection);
        SelectedTreeItem = null;
        SelectedConnection = null;
        IsDirty = true;
        AddLog(connection.Name, "INFO", Loc.T("Conn.Removed"));
    }
}
