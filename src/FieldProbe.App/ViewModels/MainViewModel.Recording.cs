using FieldProbe.Core;
using FieldProbe.App.Localization;
using System.Diagnostics;
using System.IO;
using System.Text;
using FieldProbe.App.Services;

namespace FieldProbe.App.ViewModels;

// Gravação contínua em CSV e exportação dos valores atuais.

public sealed partial class MainViewModel
{
    private void ToggleRecording()
    {
        if (_recorder.IsRecording)
        {
            var rows = _recorder.Rows;
            var path = _recorder.FilePath!;
            var duration = DateTime.Now - _recorder.StartedAt;
            _recorder.Stop();
            AddLog("FieldProbe", "INFO", Loc.F("Rec.Stopped", rows, path));
            RaiseRecording();

            if (DialogService.Confirm(Loc.F("Rec.DoneOpen", rows, duration.ToString(@"hh\:mm\:ss"), path), Loc.T("Main.RecordCsv")))
                OpenFile(path);
            return;
        }

        if (WatchItems.Count == 0)
        {
            DialogService.Error(Loc.T("Rec.NeedItems"), Loc.T("Main.RecordCsv"));
            return;
        }

        var file = DialogService.SaveFile("CSV (*.csv)|*.csv", $"fieldprobe_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        if (file is null) return;
        _recorder.Start(file);
        AddLog("FieldProbe", "INFO", Loc.F("Rec.Started", file));
        StatusText = Loc.T("Rec.Recording");
        RaiseRecording();
    }

    private void RaiseRecording()
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordingText));
        OnPropertyChanged(nameof(RecordButtonText));
    }

    /// <summary>Exporta os valores atuais da Data Access View (uma linha por item).</summary>
    private void ExportSnapshot()
    {
        var path = DialogService.SaveFile("CSV (*.csv)|*.csv", $"fieldprobe_valores_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        if (path is null) return;

        var sb = new StringBuilder("conexao;nome;endereco;tipo;valor_bruto;valor;unidade;qualidade;timestamp;alarme;erro\n");
        foreach (var w in WatchItems)
        {
            sb.Append(CsvRecorder.Escape(w.ConnectionName)).Append(';')
              .Append(CsvRecorder.Escape(w.Label)).Append(';')
              .Append(CsvRecorder.Escape(w.AddressText)).Append(';')
              .Append(w.TypeName ?? w.DataType.ToString()).Append(';')
              .Append(CsvRecorder.Escape(w.RawValueText)).Append(';')
              .Append(CsvRecorder.Escape(w.Unit.Length > 0 && w.ValueText.EndsWith(" " + w.Unit, StringComparison.Ordinal) ? w.ValueText[..^(w.Unit.Length + 1)] : w.ValueText)).Append(';')
              .Append(CsvRecorder.Escape(w.Unit)).Append(';')
              .Append(w.Quality).Append(';')
              .Append(w.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? string.Empty).Append(';')
              .Append(CsvRecorder.Escape(w.AlarmText)).Append(';')
              .Append(CsvRecorder.Escape(w.Error ?? string.Empty)).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        AddLog("FieldProbe", "INFO", Loc.F("Rec.Exported", WatchItems.Count, path));

        if (DialogService.Confirm(Loc.F("Rec.ExportedOpen", WatchItems.Count, path), Loc.T("Rec.ExportTitle")))
            OpenFile(path);
    }

    private void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AddLog("FieldProbe", "AVISO", Loc.F("Common.CouldNotOpen", path, ErrorText.Of(ex)));
        }
    }
}
