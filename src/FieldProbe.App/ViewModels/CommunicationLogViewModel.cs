using FieldProbe.App.Localization;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FieldProbe.App.Mvvm;
using FieldProbe.App.Services;

namespace FieldProbe.App.ViewModels;

/// <summary>
/// Communication log: thread-safe queue flushed in batches on the UI thread, filter, export.
/// Drivers write from any thread via <see cref="Enqueue"/>; the UI only sees <see cref="View"/>.
/// </summary>
public sealed class CommunicationLogViewModel : ObservableObject
{
    private const int MaxEntries = 20000;
    private const int MaxPerFlush = 2000;

    private readonly ConcurrentQueue<LogEntry> _pending = new();
    private readonly DispatcherTimer _timer;
    private string _filter = string.Empty;
    private bool _captureTraffic = true;
    private bool _onlyErrors;

    public CommunicationLogViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Entries);
        View.Filter = Matches;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) =>
        {
            Flush();
            Tick?.Invoke(this, EventArgs.Empty);
        };
        _timer.Start();

        ExportCommand = new RelayCommand(Export, () => Entries.Count > 0);
        ClearCommand = new RelayCommand(() => Entries.Clear());
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();

    public ICollectionView View { get; }

    public ICommand ExportCommand { get; }

    public ICommand ClearCommand { get; }

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value ?? string.Empty)) View.Refresh();
        }
    }

    /// <summary>Records the drivers' TX/RX/TRACE. When off, only status messages and errors get in.</summary>
    public bool CaptureTraffic { get => _captureTraffic; set => Set(ref _captureTraffic, value); }

    public bool OnlyErrors
    {
        get => _onlyErrors;
        set
        {
            if (Set(ref _onlyErrors, value)) View.Refresh();
        }
    }

    public bool AutoScroll { get; set; } = true;

    /// <summary>Raised after each batch (the window uses it to scroll to the end).</summary>
    public event EventHandler? Flushed;

    /// <summary>Raised on every timer cycle (200 ms), whether or not there are new entries.</summary>
    public event EventHandler? Tick;

    /// <summary>Result of the last export (for the status bar).</summary>
    public event EventHandler<string>? Exported;

    public void Add(string source, string kind, string message) =>
        Enqueue(new LogEntry(DateTime.Now, source, kind, message));

    /// <summary>Can be called from any thread.</summary>
    public void Enqueue(LogEntry entry) => _pending.Enqueue(entry);

    public void Stop() => _timer.Stop();

    /// <summary>Flushes the log in batches (avoids freezing the UI under heavy traffic).</summary>
    private void Flush()
    {
        if (_pending.IsEmpty) return;
        var count = 0;
        while (count < MaxPerFlush && _pending.TryDequeue(out var entry))
        {
            Entries.Add(entry);
            count++;
        }

        var excess = Entries.Count - MaxEntries;
        for (var i = 0; i < excess; i++) Entries.RemoveAt(0);

        Flushed?.Invoke(this, EventArgs.Empty);
    }

    private bool Matches(object obj)
    {
        if (obj is not LogEntry entry) return false;
        if (OnlyErrors && entry.Kind is not ("ERRO" or "AVISO")) return false;
        if (Filter.Length == 0) return true;
        return entry.Message.Contains(Filter, StringComparison.OrdinalIgnoreCase)
               || entry.Source.Contains(Filter, StringComparison.OrdinalIgnoreCase)
               || entry.Kind.Contains(Filter, StringComparison.OrdinalIgnoreCase)
               || entry.KindText.Contains(Filter, StringComparison.OrdinalIgnoreCase)
               || entry.Hex.Contains(Filter, StringComparison.OrdinalIgnoreCase);
    }

    private void Export()
    {
        var path = DialogService.SaveFile(Loc.T("Log.FileFilter"), $"fieldprobe_log_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        if (path is null) return;

        var sb = new StringBuilder("hora;origem;tipo;mensagem;hex\n");
        foreach (var entry in Entries)
        {
            sb.Append(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(';')
              .Append(CsvRecorder.Escape(entry.Source)).Append(';')
              .Append(entry.KindText).Append(';')
              .Append(CsvRecorder.Escape(entry.Message)).Append(';')
              .Append(entry.Hex).Append('\n');
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        Exported?.Invoke(this, path);
    }
}
