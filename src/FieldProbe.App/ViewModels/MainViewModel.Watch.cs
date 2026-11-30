using FieldProbe.App.Services;
using FieldProbe.Core;
using FieldProbe.Drivers.Modbus;

namespace FieldProbe.App.ViewModels;

// Data Access View: itens monitorados, escrita e detector de tipo.

public sealed partial class MainViewModel
{
    // ===================== Watch list =====================

    /// <summary>Conexão que recebe o item: a selecionada ou, se houver só uma no projeto, ela.</summary>
    private ConnectionViewModel? TargetConnection =>
        SelectedConnection ?? (Connections.Count == 1 ? Connections[0] : null);

    private void AddManualWatch()
    {
        var connection = TargetConnection;
        if (connection is null) return;
        AddWatch(connection, new TagAddress(ManualAddress.Trim(), ManualDataType, ManualByteOrder, ManualLength), PollIntervalMs);
        StatusText = $"{ManualAddress.Trim()} adicionado em {connection.Name}{(connection.IsOpen ? string.Empty : " (conecte para começar a ler)")}";
    }

    private void AddSelectedNode()
    {
        if (SelectedTreeItem is not TagNodeViewModel { Node.Address: { } address } node) return;

        // Variável criada pelo usuário: já tem tipo, ordem dos bytes e nome definidos
        if (node.IsCustom)
        {
            AddWatch(node.Connection, address, PollIntervalMs).DisplayName = node.Name;
            return;
        }
        AddWatch(node.Connection, address with { ByteOrder = ManualByteOrder }, PollIntervalMs);
    }

    public WatchItemViewModel AddWatch(ConnectionViewModel connection, TagAddress address, int intervalMs)
    {
        var item = new WatchItemViewModel(connection, address, intervalMs);
        item.Sampled += (watch, value) =>
        {
            if (_recorder.IsRecording) _recorder.Write(watch.ConnectionName, watch.Label, value, watch.DisplayValue(value.Value), watch.Unit);
        };

        item.AlarmChanged += OnAlarmChanged;
        WatchItems.Add(item);
        connection.ItemCount = WatchItems.Count(w => w.Connection == connection);
        if (connection.IsOpen) item.Start();
        SelectedWatchItem = item;
        IsDirty = true;
        return item;
    }

    private void EditWatch()
    {
        var item = SelectedWatchItem!;
        if (!DialogService.EditWatchItem(item)) return;
        IsDirty = true;
        AddLog(item.ConnectionName, "INFO", $"Item editado: {item.Label} ({item.AddressText}, {item.DataType}{(item.HasScaling ? $", {item.ScalingText}" : string.Empty)}{(item.Unit.Length > 0 ? $", {item.Unit}" : string.Empty)})");
    }

    /// <summary>Detectar tipo só faz sentido em registradores (HR/IR): em bits (CO/DI) o botão fica desabilitado.</summary>
    private static bool IsRegisterAddress(string text)
    {
        if (text.Trim().Length == 0) return false;
        try
        {
            return !ModbusAddress.Parse(text).IsBit;
        }
        catch (FormatException)
        {
            return true; // deixa clicar: o próprio Detectar tipo explica o formato certo
        }
    }

    private void DetectType()
    {
        if (SelectedConnection?.Driver is not IRegisterInspector inspector) return;

        ModbusAddress address;
        try
        {
            address = ModbusAddress.Parse(ManualAddress);
        }
        catch (FormatException ex)
        {
            DialogService.Error($"{ex.Message}\n\nO detector de tipo funciona com registradores Modbus, por exemplo HR:0, IR:1 ou 40001.", "Detectar tipo");
            return;
        }
        if (address.IsBit)
        {
            DialogService.Error($"{address} é um bit (Coil/Discrete Input): não há tipo para detectar. Use um registrador HR ou IR.", "Detectar tipo");
            return;
        }

        var result = DialogService.DetectType(inspector, ManualAddress.Trim(), $"{SelectedConnection.Name} · {ManualAddress.Trim()}");
        if (result is null) return;
        ManualDataType = result.Type;
        ManualByteOrder = result.Order;
        if (result.Type == DataType.String) ManualLength = result.Length;
        StatusText = $"Tipo escolhido: {result.Type} {result.OrderText} = {result.Value}. Clique em Monitorar.";
    }

    private void RemoveWatch() => RemoveWatchItem(SelectedWatchItem!);

    private void RemoveWatchItem(WatchItemViewModel item)
    {
        item.Stop();
        item.AlarmChanged -= OnAlarmChanged;
        WatchItems.Remove(item);
        item.Connection.ItemCount = WatchItems.Count(w => w.Connection == item.Connection);
        RefreshTrendItems();
        RaiseAlarmCounters();
        IsDirty = true;
    }

    private void ClearWatch()
    {
        if (!DialogService.Confirm($"Remover todos os {WatchItems.Count} itens monitorados?")) return;
        foreach (var item in WatchItems.ToList()) RemoveWatchItem(item);
    }

    private async Task WriteAsync()
    {
        var item = SelectedWatchItem!;
        var engineering = WriteValue;
        var value = item.ToRawText(engineering);
        var scaledNote = value != engineering ? $"\n(valor bruto enviado ao device: {value})" : string.Empty;

        if (ConfirmWrites && !DialogService.Confirm(
                $"Escrever o valor\n\n    {engineering} {item.Unit}{scaledNote}\n\nem {item.Label} · {item.AddressText} ({item.ConnectionName})?\n\nConfirme que a escrita é segura para o processo/máquina.",
                "Confirmar escrita"))
            return;

        try
        {
            await item.Connection.Driver.WriteAsync(item.Address, value);
            AddLog(item.ConnectionName, "WRITE", $"{item.AddressText} ← {value} ({item.DataType}): OK");
            StatusText = $"Escrita OK em {item.AddressText}";
        }
        catch (Exception ex)
        {
            AddLog(item.ConnectionName, "ERRO", $"Escrita em {item.AddressText} falhou: {ex.Message}");
            StatusText = $"Escrita falhou: {ex.Message}";
        }
    }

    private void ResetStats()
    {
        foreach (var item in WatchItems) item.ResetStatistics();
        foreach (var connection in Connections) connection.Driver.Statistics.Reset();
        AddLog("FieldProbe", "INFO", "Estatísticas e histórico zerados.");
    }

    public bool CanDetectType => SelectedConnection?.Driver is IRegisterInspector;
}
