using FieldProbe.App.Localization;
using System.IO;
using System.Windows;
using FieldProbe.App.Services;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

// Projeto .fpx: novo, abrir, salvar.

public sealed partial class MainViewModel
{
    // ===================== Projeto =====================

    private async Task NewProjectAsync()
    {
        if (!ConfirmDiscard()) return;
        await ClearAllAsync();
        ProjectPath = null;
        IsDirty = false;
    }

    private async Task OpenProjectAsync()
    {
        if (!ConfirmDiscard()) return;
        var path = DialogService.OpenFile(ProjectFile.Filter);
        if (path is null) return;
        await LoadProjectAsync(path);
    }

    public async Task LoadProjectAsync(string path)
    {
        var project = ProjectFile.Load(path);
        await ClearAllAsync();

        foreach (var settings in project.Connections)
        {
            try
            {
                CreateConnection(settings);
            }
            catch (NotSupportedException ex)
            {
                AddLog("FieldProbe", "AVISO", ErrorText.Of(ex));
            }
        }

        HmiScreens = project.Screens ?? new();

        foreach (var entry in project.WatchItems)
        {
            var connection = Connections.FirstOrDefault(c => c.Name == entry.ConnectionName);
            if (connection is null) continue;
            var item = AddWatch(connection, new TagAddress(entry.Address, entry.DataType, entry.ByteOrder, entry.Length), entry.IntervalMs);
            item.DisplayName = entry.DisplayName;
            item.Scale = entry.Scale == 0 ? 1 : entry.Scale;
            item.Offset = entry.Offset;
            item.Unit = entry.Unit;
            item.AlarmHigh = entry.AlarmHigh;
            item.AlarmLow = entry.AlarmLow;
            item.AlarmOnCommFailure = entry.AlarmOnCommFailure;
        }

        ProjectPath = path;
        IsDirty = false;
        AddLog("FieldProbe", "INFO", Loc.F("Project.Opened", Path.GetFileName(path), Connections.Count, WatchItems.Count));
    }

    private bool SaveProject(bool askPath)
    {
        var path = ProjectPath;
        if (askPath || path is null)
        {
            path = DialogService.SaveFile(ProjectFile.Filter, ProjectPath is null ? Loc.T("Project.DefaultFile") : Path.GetFileName(ProjectPath));
            if (path is null) return false;
        }

        new ProjectFile
        {
            Connections = Connections.Select(c => c.Settings).ToList(),
            WatchItems = WatchItems.Select(w => new WatchEntry
            {
                ConnectionName = w.ConnectionName,
                Address = w.Address.Address,
                DataType = w.Address.DataType,
                ByteOrder = w.Address.ByteOrder,
                Length = w.Address.Length,
                IntervalMs = w.IntervalMs,
                DisplayName = w.DisplayName,
                Scale = w.Scale,
                Offset = w.Offset,
                Unit = w.Unit,
                AlarmHigh = w.AlarmHigh,
                AlarmLow = w.AlarmLow,
                AlarmOnCommFailure = w.AlarmOnCommFailure
            }).ToList(),
            Screens = HmiScreens
        }.Save(path);

        ProjectPath = path;
        IsDirty = false;
        AddLog("FieldProbe", "INFO", Loc.F("Project.Saved", path));
        return true;
    }

    private bool ConfirmDiscard()
    {
        if (!IsDirty) return true;
        return DialogService.AskSave(Loc.T("Project.AskSave")) switch
        {
            MessageBoxResult.Yes => SaveProject(false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    /// <summary>Chamado ao fechar a janela. Retorna falso se o usuário cancelar.</summary>
    public bool CanClose() => ConfirmDiscard();

    private async Task ClearAllAsync()
    {
        foreach (var item in WatchItems.ToList()) item.Stop();
        WatchItems.Clear();
        Alarms.Clear();
        RefreshTrendItems();
        RaiseAlarmCounters();
        foreach (var connection in Connections.Where(c => c.IsOpen).ToList())
            await connection.DisconnectAsync();
        Connections.Clear();
        HmiScreens = new();
        ProjectReplaced?.Invoke(this, EventArgs.Empty);
        SelectedTreeItem = null;
        SelectedConnection = null;
        OnPropertyChanged(nameof(Summary));
    }
}
