using FieldProbe.App.Localization;
using FieldProbe.App.Services;
using FieldProbe.Core;
using FieldProbe.Drivers.Modbus;

namespace FieldProbe.App.ViewModels;

// Data Access View: monitored items, writing and type detector.

public sealed partial class MainViewModel
{
    // ===================== Watch list =====================

    /// <summary>Connection that receives the item: the selected one or, if the project has only one, that one.</summary>
    private ConnectionViewModel? TargetConnection =>
        SelectedConnection ?? (Connections.Count == 1 ? Connections[0] : null);

    private void AddManualWatch()
    {
        var connection = TargetConnection;
        if (connection is null) return;
        AddWatch(connection, new TagAddress(ManualAddress.Trim(), ManualDataType, ManualByteOrder, ManualLength), PollIntervalMs);
        StatusText = Loc.F(connection.IsOpen ? "Watch.Added" : "Watch.AddedOffline", ManualAddress.Trim(), connection.Name);
    }

    private void AddSelectedNode()
    {
        if (SelectedTreeItem is not TagNodeViewModel { Node.Address: { } address } node) return;

        // Variable created by the user: type, byte order and name are already set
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
        AddLog(item.ConnectionName, "INFO", Loc.F("Watch.Edited", item.Label, $"{item.AddressText}, {item.DataType}{(item.HasScaling ? $", {item.ScalingText}" : string.Empty)}{(item.Unit.Length > 0 ? $", {item.Unit}" : string.Empty)}"));
    }

    /// <summary>Detect type only makes sense on registers (HR/IR): on bits (CO/DI) the button is disabled.</summary>
    private static bool IsRegisterAddress(string text)
    {
        if (text.Trim().Length == 0) return false;
        try
        {
            return !ModbusAddress.Parse(text).IsBit;
        }
        catch (FormatException)
        {
            return true; // let the click through: Detect type itself explains the right format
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
            DialogService.Error(Loc.F("Detect.NotRegister", ErrorText.Of(ex)), Loc.T("Main.DetectarTipo"));
            return;
        }
        if (address.IsBit)
        {
            DialogService.Error(Loc.F("Detect.IsBit", address), Loc.T("Main.DetectarTipo"));
            return;
        }

        var result = DialogService.DetectType(inspector, ManualAddress.Trim(), $"{SelectedConnection.Name} · {ManualAddress.Trim()}");
        if (result is null) return;
        ManualDataType = result.Type;
        ManualByteOrder = result.Order;
        if (result.Type == DataType.String) ManualLength = result.Length;
        StatusText = Loc.F("Detect.Chosen", result.Type, result.OrderText, result.Value);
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
        if (!DialogService.Confirm(Loc.F("Watch.ClearConfirm", WatchItems.Count))) return;
        foreach (var item in WatchItems.ToList()) RemoveWatchItem(item);
    }

    private async Task WriteAsync()
    {
        var item = SelectedWatchItem!;
        var engineering = WriteValue;
        var value = item.ToRawText(engineering);
        var scaledNote = value != engineering ? Loc.F("Write.RawNote", value) : string.Empty;

        if (ConfirmWrites && !DialogService.Confirm(
                Loc.F("Write.Confirm", engineering, item.Unit, scaledNote, item.Label, item.AddressText, item.ConnectionName),
                Loc.T("Write.ConfirmTitle")))
            return;

        try
        {
            await item.Connection.Driver.WriteAsync(item.Address, value);
            AddLog(item.ConnectionName, "WRITE", $"{item.AddressText} ← {value} ({item.DataType}): OK");
            StatusText = Loc.F("Write.Ok", item.AddressText);
        }
        catch (Exception ex)
        {
            AddLog(item.ConnectionName, "ERRO", Loc.F("Write.FailedLog", item.AddressText, ErrorText.Of(ex)));
            StatusText = Loc.F("Write.Failed", ErrorText.Of(ex));
        }
    }

    private void ResetStats()
    {
        foreach (var item in WatchItems) item.ResetStatistics();
        foreach (var connection in Connections) connection.Driver.Statistics.Reset();
        AddLog("FieldProbe", "INFO", Loc.T("Watch.StatsReset"));
    }

    public bool CanDetectType => SelectedConnection?.Driver is IRegisterInspector;
}
