using FieldProbe.App.Localization;
using System.Collections.ObjectModel;

namespace FieldProbe.App.ViewModels;

// Alarmes por item: histórico, reconhecimento e contadores.

public sealed partial class MainViewModel
{
    // ===================== Alarmes =====================

    public ObservableCollection<AlarmEvent> Alarms { get; } = new();

    public int ActiveAlarmCount => WatchItems.Count(w => w.IsInAlarm);

    public string ActiveAlarmText => ActiveAlarmCount switch
    {
        0 => string.Empty,
        1 => Loc.T("Main.Alarm.OneActive"),
        var n => Loc.F("Main.Alarm.ManyActive", n)
    };

    public int UnacknowledgedCount => Alarms.Count(a => !a.Acknowledged);

    public string AlarmsTabHeader => UnacknowledgedCount > 0 ? Loc.F("Main.Alarm.TabCount", UnacknowledgedCount) : Loc.T("Main.Alarm.Tab");

    private void OnAlarmChanged(WatchItemViewModel item, AlarmState previous, AlarmState current)
    {
        // Saída de alarme por desconexão/parada não gera evento (não é normalização real).
        if (current == AlarmState.Normal && !item.IsRunning) return;

        var value = item.LastNumeric.HasValue
            ? $"{item.LastNumeric.Value.ToString("G6", System.Globalization.CultureInfo.CurrentCulture)} {item.Unit}".Trim()
            : item.ValueText;

        var description = current switch
        {
            AlarmState.High => Loc.F("Alarm.High", item.AlarmHigh?.ToString("G6")),
            AlarmState.Low => Loc.F("Alarm.Low", item.AlarmLow?.ToString("G6")),
            AlarmState.CommFailure => Loc.T("Alarm.CommFailure"),
            AlarmState.DeviceFault => Loc.F("Alarm.DeviceFault", item.Error),
            _ => previous switch
            {
                AlarmState.CommFailure => Loc.T("Alarm.CommRestored"),
                AlarmState.DeviceFault => Loc.T("Alarm.DeviceRunning"),
                _ => Loc.T("Alarm.ReturnedToNormal")
            }
        };

        Alarms.Insert(0, new AlarmEvent(DateTime.Now, item.ConnectionName, item.Label, item.AddressText, current, description, value));
        while (Alarms.Count > 2000) Alarms.RemoveAt(Alarms.Count - 1);

        AddLog(item.ConnectionName, current == AlarmState.Normal ? "INFO" : "ALARME", Loc.F("Alarm.Log", item.Label, item.AddressText, description, value));

        RaiseAlarmCounters();
    }

    private void AcknowledgeAlarms()
    {
        foreach (var alarm in Alarms.Where(a => !a.Acknowledged)) alarm.Acknowledged = true;
        RaiseAlarmCounters();
    }

    private void RaiseAlarmCounters()
    {
        OnPropertyChanged(nameof(ActiveAlarmCount));
        OnPropertyChanged(nameof(ActiveAlarmText));
        OnPropertyChanged(nameof(UnacknowledgedCount));
        OnPropertyChanged(nameof(AlarmsTabHeader));
    }
}
