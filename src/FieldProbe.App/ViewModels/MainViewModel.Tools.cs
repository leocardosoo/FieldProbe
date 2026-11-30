using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using FieldProbe.App.Services;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

// Scanner de rede OT e relatório de auditoria.

public sealed partial class MainViewModel
{
    /// <summary>Resultados da última varredura de rede (usados no relatório de auditoria).</summary>
    public ObservableCollection<ScanResult> ScanResults { get; } = new();

    // ===================== Scanner e auditoria =====================

    private void OpenScanner()
    {
        if (_scannerWindow is { IsLoaded: true })
        {
            _scannerWindow.Activate();
            return;
        }

        var vm = new ScannerViewModel(ScanResults, AddConnectionFromScan, () =>
        {
            _lastScanTime = DateTime.Now;
            AddLog("Scanner", "INFO", $"Varredura concluída: {ScanResults.Count} ativos.");
        });
        _scannerWindow = DialogService.ShowScanner(vm);
    }

    private void AddConnectionFromScan(ConnectionSettings settings)
    {
        var baseName = settings.Name;
        var name = baseName;
        for (var i = 2; NameInUse(name); i++) name = $"{baseName} ({i})";
        settings.Name = name;

        var connection = CreateConnection(settings);
        SelectedTreeItem = connection;
        IsDirty = true;
        AddLog(name, "INFO", $"Conexão criada pelo scanner: {settings.Protocol} · {connection.Endpoint}");
    }

    private async Task GenerateAuditAsync()
    {
        if (ScanResults.Count == 0 && Connections.Count == 0)
        {
            DialogService.Error("Nada para auditar ainda. Rode o Scanner de rede e/ou adicione conexões ao projeto.");
            return;
        }

        StatusText = "Executando diagnósticos para o relatório...";
        var audits = new List<ConnectionAudit>();
        foreach (var connection in Connections)
        {
            if (!connection.IsOpen)
            {
                audits.Add(new(connection.Name, connection.Protocol, connection.Endpoint, Array.Empty<DiagnosticItem>(),
                    "Conexão desconectada no momento da auditoria: conecte-a para incluir o diagnóstico."));
                continue;
            }
            if (connection.Driver is not IDiagnosticsProvider provider)
            {
                audits.Add(new(connection.Name, connection.Protocol, connection.Endpoint, Array.Empty<DiagnosticItem>(), "Protocolo sem diagnóstico disponível."));
                continue;
            }
            try
            {
                audits.Add(new(connection.Name, connection.Protocol, connection.Endpoint, await provider.RunDiagnosticsAsync(), null));
            }
            catch (Exception ex)
            {
                audits.Add(new(connection.Name, connection.Protocol, connection.Endpoint, Array.Empty<DiagnosticItem>(), $"Diagnóstico falhou: {ex.Message}"));
            }
        }

        var path = DialogService.SaveFile("Relatório HTML (*.html)|*.html", $"auditoria_ot_{DateTime.Now:yyyyMMdd_HHmm}.html");
        if (path is null)
        {
            StatusText = "Relatório cancelado.";
            return;
        }

        var projectName = ProjectPath is null ? "Projeto sem nome" : Path.GetFileNameWithoutExtension(ProjectPath);
        File.WriteAllText(path, AuditReport.Build(projectName, ScanResults.ToList(), _lastScanTime, audits), new UTF8Encoding(false));
        AddLog("FieldProbe", "INFO", $"Relatório de auditoria gerado: {path}");
        StatusText = "Relatório gerado. No navegador, use Ctrl+P → Salvar como PDF.";

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AddLog("FieldProbe", "AVISO", $"Não foi possível abrir o navegador: {ex.Message}");
        }
    }
}
