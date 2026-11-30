using FieldProbe.Core;
using FieldProbe.App.Localization;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FieldProbe.App.Hmi;

namespace FieldProbe.App.Views;

/// <summary>Editor profissional (desfazer, copiar, zoom) e recursos de SCADA (faixa de alarmes, faceplate).</summary>
public partial class HmiWindow
{
    private const int MaxUndo = 100;
    private const int MaxElementImageBytes = 4 * 1024 * 1024;

    // Área de transferência interna: copiar numa tela e colar em outra (ou em outra janela da IHM)
    private static List<HmiElementData> _clipboard = new();

    private static readonly JsonSerializerOptions UndoJson = new();

    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private string? _lastState;
    private bool _restoring;
    private double _editZoom = 1;

    public sealed record ZoomOption(int Percent)
    {
        public override string ToString() => $"{Percent}%";
    }

    // ===================== Desfazer / refazer =====================

    private string Snapshot() => JsonSerializer.Serialize(_screen?.Elements ?? new List<HmiElementData>(), UndoJson);

    private void ResetUndo()
    {
        _undoTimer.Stop();
        _undo.Clear();
        _redo.Clear();
        _lastState = _screen is null ? null : Snapshot();
        UpdateUndoButtons();
    }

    /// <summary>Cada alteração reinicia um pequeno atraso: arrastar ou digitar vira um passo só de desfazer.</summary>
    private void OnElementChanged()
    {
        _main.MarkDirty();
        if (_restoring || _running) return;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    /// <summary>Fecha o passo de desfazer pendente (chamado também depois de adicionar, apagar, colar, alinhar...).</summary>
    private void FlushUndo()
    {
        _undoTimer.Stop();
        if (_screen is null || _restoring) return;
        var now = Snapshot();
        if (now == _lastState) return;
        if (_lastState is not null)
        {
            _undo.Push(_lastState);
            if (_undo.Count > MaxUndo)
            {
                var keep = _undo.Take(MaxUndo).Reverse().ToList();
                _undo.Clear();
                foreach (var state in keep) _undo.Push(state);
            }
        }
        _redo.Clear();
        _lastState = now;
        UpdateUndoButtons();
    }

    private void Undo()
    {
        FlushUndo();
        if (_undo.Count == 0 || _lastState is null) return;
        _redo.Push(_lastState);
        Restore(_undo.Pop());
        StatusText.Text = Loc.T("Hmi.Undone");
    }

    private void Redo()
    {
        FlushUndo();
        if (_redo.Count == 0 || _lastState is null) return;
        _undo.Push(_lastState);
        Restore(_redo.Pop());
        StatusText.Text = Loc.T("Hmi.Redone");
    }

    private void Restore(string json)
    {
        if (_screen is null) return;
        _restoring = true;
        try
        {
            var list = JsonSerializer.Deserialize<List<HmiElementData>>(json, UndoJson) ?? new List<HmiElementData>();
            _screen.Elements.Clear();
            _screen.Elements.AddRange(list);
            _elements.Clear();
            foreach (var data in list) _elements.Add(Wrap(data));
            _lastState = json;
            Select(null);
        }
        finally
        {
            _restoring = false;
        }
        _main.MarkDirty();
        UpdateUndoButtons();
        UpdateStatus();
    }

    private void UpdateUndoButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0 || _undoTimer.IsEnabled;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    // ===================== Copiar / colar =====================

    private void Copy_Click(object sender, RoutedEventArgs e) => CopySelection();

    private void Paste_Click(object sender, RoutedEventArgs e) => PasteClipboard();

    private void CopySelection()
    {
        if (_selection.Count == 0) return;
        _clipboard = _selection.Select(x => x.Data.Clone()).ToList();
        StatusText.Text = Loc.F("Hmi.Copied", _clipboard.Count);
    }

    private void PasteClipboard()
    {
        if (_clipboard.Count == 0)
        {
            StatusText.Text = Loc.T("Hmi.NothingCopied");
            return;
        }
        PasteData(_clipboard.Select(x => x.Clone()).ToList(), 20);
    }

    /// <summary>Insere cópias deslocadas e seleciona o que foi colado.</summary>
    private void PasteData(List<HmiElementData> items, double offset)
    {
        if (_screen is null || items.Count == 0) return;
        var pasted = new List<HmiElementViewModel>();
        foreach (var data in items)
        {
            data.X = Math.Clamp(data.X + offset, 0, Math.Max(0, Surface.Width - data.Width));
            data.Y = Math.Clamp(data.Y + offset, 0, Math.Max(0, Surface.Height - data.Height));
            data.Locked = false;
            _screen.Elements.Add(data);
            var vm = Wrap(data);
            _elements.Add(vm);
            pasted.Add(vm);
        }
        SetSelection(pasted);
        FlushUndo();
        _main.MarkDirty();
        UpdateStatus();
    }

    // ===================== Zoom =====================

    private void ZoomBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ZoomBox.SelectedItem is not ZoomOption option) return;
        _editZoom = option.Percent / 100.0;
        if (!_running) ApplyZoom(_editZoom);
    }

    private void ApplyZoom(double zoom)
    {
        ZoomTransform.ScaleX = zoom;
        ZoomTransform.ScaleY = zoom;
    }

    private void SurfaceScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_running || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || ZoomBox.ItemsSource is not List<ZoomOption> options) return;
        var index = ZoomBox.SelectedIndex + (e.Delta > 0 ? 1 : -1);
        ZoomBox.SelectedIndex = Math.Clamp(index, 0, options.Count - 1);
        e.Handled = true;
    }

    // ===================== Imagem do elemento =====================

    private void PickElementImage(HmiElementViewModel vm)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Hmi.ElementImageTitle"),
            Filter = Loc.T("Hmi.ElementImageFilter")
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            if (bytes.Length > MaxElementImageBytes)
            {
                StatusText.Text = Loc.F("Hmi.ElementImageTooBig", bytes.Length / 1024 / 1024, MaxElementImageBytes / 1024 / 1024);
                return;
            }
            LoadImage(bytes); // valida o formato antes de guardar
            vm.SetImage(Convert.ToBase64String(bytes));
            FlushUndo();
            StatusText.Text = Loc.F("Hmi.ElementImageSet", Path.GetFileName(dialog.FileName), bytes.Length / 1024);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FormatException)
        {
            StatusText.Text = Loc.F("Hmi.ImageOpenFailed", ErrorText.Of(ex));
        }
    }

    // ===================== Faixa de alarmes =====================

    private void UpdateAlarmBanner()
    {
        if (!_running) return;
        var active = _main.WatchItems.Count(w => w.IsInAlarm);
        var unacknowledged = _main.Alarms.Count(a => !a.Acknowledged);
        var latest = _main.Alarms.FirstOrDefault(a => !a.IsReturnToNormal);

        if (active == 0 && unacknowledged == 0)
        {
            AlarmBanner.Background = Brushes.SeaGreen;
            AlarmBannerText.Text = Loc.T("Hmi.NoActiveAlarms");
            AckButton.Visibility = Visibility.Collapsed;
            return;
        }

        AlarmBanner.Background = new SolidColorBrush(unacknowledged > 0 ? Color.FromRgb(0xCF, 0x22, 0x2E) : Color.FromRgb(0x9A, 0x67, 0x00));
        var last = latest is null ? string.Empty : Loc.F("Hmi.AlarmLast", latest.Time, latest.Item, latest.Address, latest.Description, latest.Value);
        AlarmBannerText.Text = Loc.F("Hmi.AlarmBanner", active, unacknowledged, last);
        AckButton.Visibility = unacknowledged > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Acknowledge_Click(object sender, RoutedEventArgs e)
    {
        if (_main.AcknowledgeAlarmsCommand.CanExecute(null)) _main.AcknowledgeAlarmsCommand.Execute(null);
        UpdateAlarmBanner();
    }

    // ===================== Faceplate =====================

    private void OpenFaceplate(HmiElementViewModel vm)
    {
        var window = new FaceplateWindow(vm) { Owner = this };
        window.Show();
    }
}
