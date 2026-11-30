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
        1 => "⚠ 1 alarme ativo",
        var n => $"⚠ {n} alarmes ativos"
    };

    public int UnacknowledgedCount => Alarms.Count(a => !a.Acknowledged);

    public string AlarmsTabHeader => UnacknowledgedCount > 0 ? $"Alarmes ({UnacknowledgedCount})" : "Alarmes";

    private void OnAlarmChanged(WatchItemViewModel item, AlarmState previous, AlarmState current)
    {
        // Saída de alarme por desconexão/parada não gera evento (não é normalização real).
        if (current == AlarmState.Normal && !item.IsRunning) return;

        var value = item.LastNumeric.HasValue
            ? $"{item.LastNumeric.Value.ToString("G6", System.Globalization.CultureInfo.CurrentCulture)} {item.Unit}".Trim()
            : item.ValueText;

        var description = current switch
        {
            AlarmState.High => $"ALARME ALTO (> {item.AlarmHigh?.ToString("G6")})",
            AlarmState.Low => $"ALARME BAIXO (< {item.AlarmLow?.ToString("G6")})",
            AlarmState.CommFailure => "FALHA DE COMUNICAÇÃO",
            AlarmState.DeviceFault => $"EQUIPAMENTO EM FALHA: {item.Error}",
            _ => previous switch
            {
                AlarmState.CommFailure => "Comunicação restabelecida",
                AlarmState.DeviceFault => "Equipamento voltou a rodar",
                _ => "Retornou ao normal"
            }
        };

        Alarms.Insert(0, new AlarmEvent(DateTime.Now, item.ConnectionName, item.Label, item.AddressText, current, description, value));
        while (Alarms.Count > 2000) Alarms.RemoveAt(Alarms.Count - 1);

        AddLog(item.ConnectionName, current == AlarmState.Normal ? "INFO" : "ALARME", $"{item.Label} ({item.AddressText}): {description} · valor {value}");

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
