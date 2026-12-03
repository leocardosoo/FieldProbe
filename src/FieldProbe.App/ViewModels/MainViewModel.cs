using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using FieldProbe.App.Localization;
using FieldProbe.App.Mvvm;
using FieldProbe.App.Services;
using FieldProbe.Core;
using FieldProbe.Drivers.OpcUa;

namespace FieldProbe.App.ViewModels;

/// <summary>
/// Main window ViewModel. Split into partial files by area:
/// Connections, Variables, Watch, Recording, Alarms, Tools e Project.
/// The communication log lives in <see cref="CommunicationLogViewModel"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CsvRecorder _recorder = new();

    private object? _selectedTreeItem;
    private ConnectionViewModel? _selectedConnection;
    private WatchItemViewModel? _selectedWatchItem;
    private string _manualAddress = string.Empty;
    private DataType _manualDataType = DataType.Auto;
    private ByteOrder _manualByteOrder = ByteOrder.ABCD;
    private int _manualLength = 1;
    private int _pollIntervalMs = 1000;
    private string _writeValue = string.Empty;
    private bool _confirmWrites = true;
    private string _statusText = Loc.T("Status.Ready");
    private string? _projectPath;
    private bool _isDirty;
    private DateTime? _lastScanTime;
    private string? _addressProtocol;
    private DateTime _lastRecordingRefresh;
    private IReadOnlyList<WatchItemViewModel> _trendItems = Array.Empty<WatchItemViewModel>();
    private int _trendWindowSeconds;
    private bool _trendPaused;
    private Views.ScannerWindow? _scannerWindow;

    public MainViewModel()
    {
        Logs.Tick += (_, _) =>
        {
            if (_recorder.IsRecording && (DateTime.Now - _lastRecordingRefresh).TotalSeconds >= 1)
            {
                _lastRecordingRefresh = DateTime.Now;
                OnPropertyChanged(nameof(RecordingText));
            }
        };
        Logs.Exported += (_, path) => StatusText = Loc.F("Status.LogExported", path);

        NewConnectionCommand = new RelayCommand(NewConnection);
        EditConnectionCommand = new RelayCommand(EditConnection, () => SelectedConnection is { IsOpen: false });
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, HandleError, () => SelectedConnection is { IsOpen: false, IsBusy: false });
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, HandleError, () => SelectedConnection is { IsOpen: true });
        ConnectAllCommand = new AsyncRelayCommand(ConnectAllAsync, HandleError, () => Connections.Any(c => !c.IsOpen));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, HandleError, () => SelectedConnection is { IsOpen: true });
        DiagnosticsCommand = new AsyncRelayCommand(DiagnosticsAsync, HandleError, () => SelectedConnection is { IsOpen: true, SupportsDiagnostics: true });
        ScanAddressesCommand = new AsyncRelayCommand(ScanAddressesAsync, HandleError, () => SelectedConnection is { IsOpen: true, SupportsAddressScan: true });
        RemoveConnectionCommand = new AsyncRelayCommand(RemoveConnectionAsync, HandleError, () => SelectedConnection is not null);

        AddManualWatchCommand = new RelayCommand(AddManualWatch, () => TargetConnection is not null && ManualAddress.Trim().Length > 0);
        AddSelectedNodeCommand = new RelayCommand(AddSelectedNode, () => SelectedTreeItem is TagNodeViewModel { IsVariable: true });
        AddVariableCommand = new AsyncRelayCommand(AddVariableAsync, HandleError, () =>
            SelectedTreeItem is TagNodeViewModel node && (node.CanAddVariable || node.IsCustom) ||
            SelectedTreeItem is ConnectionViewModel { SupportsFreeVariables: true });
        RemoveFolderCommand = new AsyncRelayCommand(RemoveFolderAsync, HandleError, () =>
            SelectedTreeItem is TagNodeViewModel node && FolderKey(node) is { } key &&
            node.Connection.Driver is IRemovableFolders removable && removable.CanRemoveFolder(key));
        EditVariableCommand = new RelayCommand(EditVariable, () => SelectedTreeItem is TagNodeViewModel { IsCustom: true });
        RemoveVariableCommand = new RelayCommand(RemoveVariable, () => SelectedTreeItem is TagNodeViewModel { IsCustom: true });
        RemoveWatchCommand = new RelayCommand(RemoveWatch, () => SelectedWatchItem is not null);
        ClearWatchCommand = new RelayCommand(ClearWatch, () => WatchItems.Count > 0);
        WriteCommand = new AsyncRelayCommand(WriteAsync, HandleError, () => SelectedWatchItem is not null && WriteValue.Length > 0);
        ResetStatsCommand = new RelayCommand(ResetStats);
        ToggleRecordingCommand = new RelayCommand(ToggleRecording);
        ExportSnapshotCommand = new RelayCommand(ExportSnapshot, () => WatchItems.Count > 0);

        NewProjectCommand = new AsyncRelayCommand(NewProjectAsync, HandleError);
        OpenProjectCommand = new AsyncRelayCommand(OpenProjectAsync, HandleError);
        SaveProjectCommand = new RelayCommand(() => SaveProject(false));
        SaveProjectAsCommand = new RelayCommand(() => SaveProject(true));
        AboutCommand = new RelayCommand(DialogService.ShowAbout);
        SetLanguageCommand = new RelayCommand<string>(code =>
            Loc.Apply(code == "en" ? AppLanguage.English : AppLanguage.Portuguese));
        // Texts built in code (title, summary, help...) are recomputed in the new language
        Loc.LanguageChanged += (_, _) =>
        {
            StatusText = Loc.Retranslate(StatusText, "Status.Ready")!;
            TrendWindows = CreateTrendWindows();
            OnPropertyChanged(string.Empty);
            foreach (var connection in Connections) connection.RefreshTexts();
            // Tree folders and names come from the driver in the current language: reload the open connections
            foreach (var connection in Connections.Where(c => c.IsOpen).ToList()) _ = ReloadTreeAsync(connection);
            foreach (var item in WatchItems) item.RefreshTexts();
        };
        ToggleThemeCommand = new RelayCommand(() =>
        {
            ThemeManager.Toggle();
            OnPropertyChanged(nameof(IsDarkTheme));
            OnPropertyChanged(nameof(ThemeButtonText));
        });

        EditWatchCommand = new RelayCommand(EditWatch, () => SelectedWatchItem is not null);
        DetectTypeCommand = new RelayCommand(DetectType, () => SelectedConnection is { IsOpen: true, Driver: IRegisterInspector } && IsRegisterAddress(ManualAddress));
        OpenScannerCommand = new RelayCommand(OpenScanner);
        CertificatesCommand = new RelayCommand(DialogService.ShowCertificates);
        CertificateManagerCommand = new RelayCommand(DialogService.ShowCertificateManager);
        OpenHmiCommand = new RelayCommand(() => DialogService.ShowHmi(this));
        AuditReportCommand = new AsyncRelayCommand(GenerateAuditAsync, HandleError);
        AcknowledgeAlarmsCommand = new RelayCommand(AcknowledgeAlarms, () => Alarms.Any(a => !a.Acknowledged));
        ClearAlarmsCommand = new RelayCommand(() => Alarms.Clear(), () => Alarms.Count > 0);
        Alarms.CollectionChanged += (_, _) => RaiseAlarmCounters(); // tab counter always up to date

        AddLog("FieldProbe", "INFO", Loc.F("Log.Started", AppInfo.Version, string.Join(", ", DriverRegistry.Protocols)));
        CheckCertificateExpiry();
    }

    // ===================== Collections =====================

    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();

    public ObservableCollection<WatchItemViewModel> WatchItems { get; } = new();

    /// <summary>The project's test screens (HMI).</summary>
    public List<FieldProbe.App.Hmi.HmiScreenData> HmiScreens { get; private set; } = new();

    /// <summary>The project was replaced (new/opened): windows bound to the old project close.</summary>
    public event EventHandler? ProjectReplaced;

    /// <summary>Marks the project as changed (e.g. an edit on the test screen).</summary>
    public void MarkDirty() => IsDirty = true;

    /// <summary>Communication log (traffic, status, errors).</summary>
    public CommunicationLogViewModel Logs { get; } = new();

    public DataType[] DataTypes { get; } = Enum.GetValues<DataType>();

    public ByteOrder[] ByteOrders { get; } = Enum.GetValues<ByteOrder>();

    // ===================== Selection =====================

    public object? SelectedTreeItem
    {
        get => _selectedTreeItem;
        set
        {
            if (!Set(ref _selectedTreeItem, value)) return;

            SelectedConnection = value switch
            {
                ConnectionViewModel c => c,
                TagNodeViewModel n => n.Connection,
                _ => SelectedConnection
            };

            if (value is TagNodeViewModel { Node.Address: { } address } node)
            {
                _addressProtocol = node.Connection.Protocol;
                ManualAddress = address.Address;
                ManualDataType = address.DataType;
                ManualLength = address.Length;
                if (node.IsCustom) ManualByteOrder = address.ByteOrder;
            }
            else if (value is TagNodeViewModel { Node.AddressHint: { } hint } folder)
            {
                // Folder (DB, Modbus area): the address field follows the selection, already in the folder's format
                _addressProtocol = folder.Connection.Protocol;
                ManualAddress = hint;
                ManualDataType = DataType.Auto;
                ManualLength = 1;
            }
        }
    }

    public ConnectionViewModel? SelectedConnection
    {
        get => _selectedConnection;
        private set
        {
            if (!Set(ref _selectedConnection, value)) return;
            OnPropertyChanged(nameof(AddressHelp));
            OnPropertyChanged(nameof(ByteOrderEnabled));
            OnPropertyChanged(nameof(CanDetectType));
            if (value is not null && value.Protocol != _addressProtocol)
            {
                ManualAddress = value.Info.AddressExample;
                ManualDataType = value.Info.DefaultDataType;
                ManualByteOrder = ByteOrder.ABCD;
                ManualLength = 1;
                _addressProtocol = value.Protocol;
            }
        }
    }

    public WatchItemViewModel? SelectedWatchItem
    {
        get => _selectedWatchItem;
        set
        {
            if (Set(ref _selectedWatchItem, value)) RefreshTrendItems();
        }
    }

    public string AddressHelp => SelectedConnection is null
        ? Loc.T("Main.AddressHelp.NoConnection")
        : $"{SelectedConnection.Protocol}: {SelectedConnection.Info.AddressHelp}";

    public bool ByteOrderEnabled => SelectedConnection?.Info.SupportsByteOrder == true;

    // ===================== Item form =====================

    public string ManualAddress { get => _manualAddress; set => Set(ref _manualAddress, value ?? string.Empty); }
    public DataType ManualDataType { get => _manualDataType; set => Set(ref _manualDataType, value); }
    public ByteOrder ManualByteOrder { get => _manualByteOrder; set => Set(ref _manualByteOrder, value); }
    public int ManualLength { get => _manualLength; set => Set(ref _manualLength, Math.Clamp(value, 1, 250)); }
    public int PollIntervalMs { get => _pollIntervalMs; set => Set(ref _pollIntervalMs, Math.Clamp(value, 20, 3600000)); }
    public string WriteValue { get => _writeValue; set => Set(ref _writeValue, value ?? string.Empty); }

    // ===================== Options =====================

    public bool ConfirmWrites { get => _confirmWrites; set => Set(ref _confirmWrites, value); }

    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public bool IsRecording => _recorder.IsRecording;

    public string RecordingText => _recorder.IsRecording
        ? Loc.F("Main.Recording", Path.GetFileName(_recorder.FilePath), _recorder.Rows, (DateTime.Now - _recorder.StartedAt).ToString(@"hh\:mm\:ss"))
        : string.Empty;

    public string RecordButtonText => _recorder.IsRecording ? Loc.T("Main.StopRecording") : Loc.T("Main.RecordCsv");

    public string Title => $"FieldProbe · {(ProjectPath is null ? Loc.T("Main.NewProjectTitle") : Path.GetFileName(ProjectPath))}{(IsDirty ? " *" : string.Empty)}";

    public string Summary => Loc.F("Main.Summary", Connections.Count(c => c.IsOpen), Connections.Count, WatchItems.Count);

    private string? ProjectPath
    {
        get => _projectPath;
        set
        {
            _projectPath = value;
            OnPropertyChanged(nameof(Title));
        }
    }

    private bool IsDirty
    {
        get => _isDirty;
        set
        {
            _isDirty = value;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Summary));
        }
    }

    // ===================== Comandos =====================

    public ICommand NewConnectionCommand { get; }
    public ICommand EditConnectionCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand ConnectAllCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand DiagnosticsCommand { get; }

    public ICommand ScanAddressesCommand { get; }
    public ICommand RemoveConnectionCommand { get; }
    public ICommand AddManualWatchCommand { get; }
    public ICommand AddSelectedNodeCommand { get; }

    public ICommand AddVariableCommand { get; }

    public ICommand EditVariableCommand { get; }

    public ICommand RemoveFolderCommand { get; }

    public ICommand RemoveVariableCommand { get; }
    public ICommand RemoveWatchCommand { get; }
    public ICommand ClearWatchCommand { get; }
    public ICommand WriteCommand { get; }
    public ICommand ResetStatsCommand { get; }
    public ICommand ToggleRecordingCommand { get; }
    public ICommand ExportSnapshotCommand { get; }
    public ICommand NewProjectCommand { get; }
    public ICommand OpenProjectCommand { get; }
    public ICommand SaveProjectCommand { get; }
    public ICommand SaveProjectAsCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand SetLanguageCommand { get; }

    public bool IsPortuguese => Loc.Language == AppLanguage.Portuguese;
    public bool IsEnglish => Loc.Language == AppLanguage.English;

    public bool IsDarkTheme => ThemeManager.Current == AppTheme.Dark;

    public string ThemeButtonText => IsDarkTheme ? Loc.T("Main.Theme.ToLight") : Loc.T("Main.Theme.ToDark");
    public ICommand EditWatchCommand { get; }
    public ICommand DetectTypeCommand { get; }
    public ICommand OpenScannerCommand { get; }
    public ICommand CertificatesCommand { get; }
    public ICommand CertificateManagerCommand { get; }

    public ICommand OpenHmiCommand { get; }
    public ICommand AuditReportCommand { get; }
    public ICommand AcknowledgeAlarmsCommand { get; }
    public ICommand ClearAlarmsCommand { get; }

    // ===================== Trend =====================

    /// <summary>Item shown in the chart (the one selected in the Data Access View).</summary>
    public IReadOnlyList<WatchItemViewModel> TrendItems
    {
        get => _trendItems;
        private set => Set(ref _trendItems, value);
    }

    private IReadOnlyList<TrendWindowOption> _trendWindows = CreateTrendWindows();

    /// <summary>Chart window options (rebuilt on language change so the "All" label follows).</summary>
    public IReadOnlyList<TrendWindowOption> TrendWindows
    {
        get => _trendWindows;
        private set
        {
            var seconds = TrendWindowSeconds;
            Set(ref _trendWindows, value);
            TrendWindowSeconds = -1;      // forces the ComboBox to reselect in the new list
            TrendWindowSeconds = seconds;
        }
    }

    private static IReadOnlyList<TrendWindowOption> CreateTrendWindows() => new[]
    {
        new TrendWindowOption(Loc.T("Main.Trend.All"), 0),
        new TrendWindowOption("1 min", 60),
        new TrendWindowOption("5 min", 300),
        new TrendWindowOption("15 min", 900),
        new TrendWindowOption("1 h", 3600)
    };

    public int TrendWindowSeconds { get => _trendWindowSeconds; set => Set(ref _trendWindowSeconds, value); }
    public bool TrendPaused { get => _trendPaused; set => Set(ref _trendPaused, value); }

    private void RefreshTrendItems() =>
        TrendItems = SelectedWatchItem is null ? Array.Empty<WatchItemViewModel>() : new[] { SelectedWatchItem };

    /// <summary>Reloads the tree of an open connection, keeping it expanded or collapsed as it was.</summary>
    private async Task ReloadTreeAsync(ConnectionViewModel connection)
    {
        var expanded = connection.IsExpanded;
        try
        {
            await connection.RefreshAsync();
            connection.IsExpanded = expanded;
        }
        catch (Exception ex)
        {
            AddLog(connection.Name, "AVISO", Loc.F("Conn.BrowseUnavailable", ErrorText.Of(ex)));
        }
    }

    // ===================== Log =====================

    public void AddLog(string source, string kind, string message) => Logs.Add(source, kind, message);

    /// <summary>
    /// On startup: warns in the log if FieldProbe's OPC UA certificate or a trusted server's certificate
    /// has expired or expires within 30 days (an expired certificate silently stops secure connections).
    /// </summary>
    private void CheckCertificateExpiry()
    {
        try
        {
            using (var own = OpcUaCertificateStore.GetCurrent())
            {
                if (own is not null) WarnExpiry(Loc.T("CertWarn.DoFieldProbe"), own);
            }
            foreach (var trusted in OpcUaTrustList.Default.Trusted())
                using (trusted)
                    WarnExpiry(Loc.F("CertWarn.DoServidor", OpcUaTrustList.DisplayName(trusted)), trusted);
        }
        catch (Exception ex)
        {
            AddLog("OPC UA", "AVISO", Loc.F("CertWarn.FalhaAoVerificar", ErrorText.Of(ex)));
        }

        void WarnExpiry(string who, System.Security.Cryptography.X509Certificates.X509Certificate2 cert)
        {
            var days = OpcUaTrustList.DaysToExpiry(cert);
            var date = cert.NotAfter.ToString("d", Loc.Culture);
            if (days < 0)
                AddLog("OPC UA", "ERRO", Loc.F("CertWarn.Vencido", who, date));
            else if (days <= OpcUaTrustList.ExpiryWarningDays)
                AddLog("OPC UA", "AVISO", Loc.F("CertWarn.VenceEm", who, days, date));
        }
    }

    private void HandleError(Exception ex)
    {
        AddLog("FieldProbe", "ERRO", ErrorText.Of(ex));
        StatusText = Loc.F("Status.Error", ErrorText.Of(ex));
    }

    public void Dispose()
    {
        Logs.Stop();
        _scannerWindow?.Close();
        foreach (var item in WatchItems) item.Stop();
        foreach (var connection in Connections)
        {
            try
            {
                connection.Driver.DisconnectAsync().Wait(1500);
            }
            catch
            {
                // encerrando
            }
        }
        _recorder.Dispose();
    }
}

public sealed record TrendWindowOption(string Label, int Seconds);
