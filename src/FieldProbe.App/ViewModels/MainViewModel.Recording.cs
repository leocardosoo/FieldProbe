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
            AddLog("FieldProbe", "INFO", $"Gravação encerrada: {rows} linhas em {path}");
            RaiseRecording();

            if (DialogService.Confirm($"Gravação concluída.\n\n{rows} leituras em {duration:hh\\:mm\\:ss}\n{path}\n\nAbrir o arquivo agora?", "Gravar CSV"))
                OpenFile(path);
            return;
        }

        if (WatchItems.Count == 0)
        {
            DialogService.Error("Adicione itens à Data Access View antes de gravar: a gravação registra cada leitura desses itens.", "Gravar CSV");
            return;
        }

        var file = DialogService.SaveFile("CSV (*.csv)|*.csv", $"fieldprobe_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        if (file is null) return;
        _recorder.Start(file);
        AddLog("FieldProbe", "INFO", $"Gravação iniciada em {file}. Cada leitura dos itens monitorados vira uma linha; clique em 'Parar gravação' para finalizar.");
        StatusText = "Gravando... clique em 'Parar gravação' para finalizar.";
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
        AddLog("FieldProbe", "INFO", $"Valores atuais exportados: {WatchItems.Count} itens em {path}");

        if (DialogService.Confirm($"{WatchItems.Count} itens exportados para\n{path}\n\nAbrir o arquivo agora?", "Exportar valores"))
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
            AddLog("FieldProbe", "AVISO", $"Não foi possível abrir {path}: {ex.Message}");
        }
    }
}
