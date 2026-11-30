using FieldProbe.App.Services;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

// Conexões: criar, editar, conectar, diagnosticar e remover.

public sealed partial class MainViewModel
{
    // ===================== Conexões =====================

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
        AddLog(settings.Name, "INFO", $"Conexão criada: {settings.Protocol} · {connection.Endpoint}");
    }

    private void EditConnection()
    {
        var connection = SelectedConnection!;
        var settings = DialogService.EditConnection(connection.Settings.Clone(), NameInUse, Connections.Count);
        if (settings is null) return;

        if (!settings.Protocol.Equals(connection.Protocol, StringComparison.OrdinalIgnoreCase))
        {
            // Protocolo mudou: recria a conexão (o driver é outro); itens monitorados são descartados.
            foreach (var item in WatchItems.Where(w => w.Connection == connection).ToList()) RemoveWatchItem(item);
            Connections.Remove(connection);
            SelectedTreeItem = CreateConnection(settings);
        }
        else
        {
            connection.UpdateSettings(settings);
        }

        IsDirty = true;
        AddLog(settings.Name, "INFO", "Conexão editada.");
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
        StatusText = $"Conectando {connection.Name}...";
        await connection.ConnectAsync();
        StatusText = $"{connection.Name}: conectado";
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
                AddLog(connection.Name, "ERRO", $"Falha ao conectar: {ex.Message}");
            }
        }
        OnPropertyChanged(nameof(Summary));
    }

    private async Task DisconnectAsync()
    {
        var connection = SelectedConnection!;
        await connection.DisconnectAsync();
        StatusText = $"{connection.Name}: desconectado";
        OnPropertyChanged(nameof(Summary));
    }

    private async Task RefreshAsync()
    {
        var connection = SelectedConnection!;
        await connection.RefreshAsync();
        StatusText = $"{connection.Name}: árvore atualizada";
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
        AddLog(connection.Name, "INFO", $"{scanner.AddressScanTitle}: árvore atualizada com {selected.Count} bloco(s)");
        StatusText = $"{connection.Name}: árvore atualizada com o resultado da busca";
    }

    private async Task DiagnosticsAsync()
    {
        var connection = SelectedConnection!;
        if (connection.Driver is not IDiagnosticsProvider provider) return;

        StatusText = $"Diagnosticando {connection.Name}...";
        var items = await provider.RunDiagnosticsAsync();
        foreach (var item in items)
            AddLog(connection.Name, item.Severity is DiagnosticSeverity.Critical or DiagnosticSeverity.Warning ? "AVISO" : "DIAG", $"[{item.Category}] {item.Message}");

        DialogService.ShowDiagnostics($"Diagnóstico · {connection.Name} ({connection.Protocol})", items);
        StatusText = $"Diagnóstico de {connection.Name} concluído";
    }

    private async Task RemoveConnectionAsync()
    {
        var connection = SelectedConnection!;
        var items = WatchItems.Count(w => w.Connection == connection);
        if (!DialogService.Confirm($"Remover a conexão '{connection.Name}'{(items > 0 ? $" e seus {items} itens monitorados" : string.Empty)}?"))
            return;

        if (connection.IsOpen) await connection.DisconnectAsync();
        foreach (var item in WatchItems.Where(w => w.Connection == connection).ToList()) RemoveWatchItem(item);

        Connections.Remove(connection);
        SelectedTreeItem = null;
        SelectedConnection = null;
        IsDirty = true;
        AddLog(connection.Name, "INFO", "Conexão removida.");
    }
}
