using FieldProbe.App.Localization;
using System.Collections.ObjectModel;
using System.Windows;
using FieldProbe.App.Mvvm;
using FieldProbe.Core;
using FieldProbe.Drivers.OpcUa;
using FieldProbe.App.Services;
using FieldProbe.App.Views;

namespace FieldProbe.App.ViewModels;

/// <summary>A project connection (one device) and its browse tree.</summary>
public sealed class ConnectionViewModel : ObservableObject
{
    /// <summary>Recomputes the displayed texts (language change).</summary>
    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    private bool _isOpen;
    private bool _isBusy;
    private bool _isExpanded = true;
    private bool _isLinkUp;
    private string _status = Loc.T("Conn.State.Disconnected");

    public ConnectionViewModel(ConnectionSettings settings)
    {
        Settings = settings;
        Driver = DriverRegistry.Get(settings.Protocol).Factory();
        Driver.StatusChanged += (_, message) => Ui(() =>
        {
            Status = message;
            IsLinkUp = Driver.IsConnected;
        });
    }

    public ConnectionSettings Settings { get; private set; }

    /// <summary>Protocol metadata in the current language (the registry is rebuilt when the language changes).</summary>
    public DriverInfo Info => DriverRegistry.Get(Settings.Protocol);

    public IProtocolDriver Driver { get; }

    public string Name => Settings.Name;

    public string Protocol => Settings.Protocol;

    public string Endpoint => Info.UsesPort ? $"{Settings.Host}:{Settings.Port}" : Settings.Host;

    public bool SupportsDiagnostics => Driver is IDiagnosticsProvider;

    public bool SupportsAddressScan => Driver is IAddressScanner;

    /// <summary>Accepts a variable with a free address (the folder comes from the address): S7, Modbus, Mitsubishi and Omron.</summary>
    public bool SupportsFreeVariables => Driver is IAddressScanner or FieldProbe.Drivers.Mitsubishi.MitsubishiDriver or FieldProbe.Drivers.Omron.OmronDriver;

    public ObservableCollection<TagNodeViewModel> Nodes { get; } = new();

    /// <summary>Session opened by the user (may be momentarily down and reconnecting).</summary>
    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (Set(ref _isOpen, value)) RaiseState();
        }
    }

    /// <summary>Communication link active right now.</summary>
    public bool IsLinkUp
    {
        get => _isLinkUp;
        private set
        {
            if (Set(ref _isLinkUp, value)) RaiseState();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) RaiseState();
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value)) RaiseState();
        }
    }

    private int _itemCount;
    private bool _lastAttemptFailed;

    /// <summary>Short protocol name for the colored badge in the tree.</summary>
    public string ProtocolBadge => Settings.Protocol switch
    {
        var p when p.StartsWith("Modbus RTU", StringComparison.OrdinalIgnoreCase) => "RTU",
        var p when p.StartsWith("Modbus", StringComparison.OrdinalIgnoreCase) => "MODBUS",
        var p when p.StartsWith("OPC", StringComparison.OrdinalIgnoreCase) => "OPC UA",
        var p when p.StartsWith("MQTT", StringComparison.OrdinalIgnoreCase) => "MQTT",
        var p when p.StartsWith("Siemens", StringComparison.OrdinalIgnoreCase) => "S7",
        var p when p.StartsWith("EtherNet", StringComparison.OrdinalIgnoreCase) => "EIP",
        var p when p.StartsWith("Mitsubishi", StringComparison.OrdinalIgnoreCase) => "MELSEC",
        var p when p.StartsWith("Omron", StringComparison.OrdinalIgnoreCase) => "FINS",
        var p => p.Length > 6 ? p[..6].ToUpperInvariant() : p.ToUpperInvariant()
    };

    /// <summary>Protocol family (used for colors): Modbus, OpcUa, Mqtt, S7, Eip, Melsec, Fins.</summary>
    public string ProtocolFamily => ProtocolBadge switch
    {
        "MODBUS" or "RTU" => "Modbus",
        "OPC UA" => "OpcUa",
        "MQTT" => "Mqtt",
        "S7" => "S7",
        "EIP" => "Eip",
        "MELSEC" => "Melsec",
        "FINS" => "Fins",
        _ => "Other"
    };

    /// <summary>Summary state: Connected, Connecting, Reconnecting, Failed, Disconnected.</summary>
    public string StateKind =>
        IsBusy ? "Connecting"
        : IsOpen && IsLinkUp ? "Connected"
        : IsOpen ? "Reconnecting"
        : _lastAttemptFailed ? "Failed"
        : "Disconnected";

    public string StateText => StateKind switch
    {
        "Connecting" => Loc.T("Conn.State.Connecting"),
        "Connected" => Loc.T("Conn.State.Connected"),
        "Reconnecting" => Loc.T("Conn.State.Reconnecting"),
        "Failed" => Loc.T("Conn.State.Failed"),
        _ => Loc.T("Conn.State.Disconnected")
    };

    /// <summary>Detailed message only when there is something to explain (failure or reconnection).</summary>
    public bool ShowDetail => StateKind is "Failed" or "Reconnecting";

    public int ItemCount
    {
        get => _itemCount;
        set
        {
            if (Set(ref _itemCount, value))
            {
                OnPropertyChanged(nameof(Subtitle));
                OnPropertyChanged(nameof(ItemCountText));
            }
        }
    }

    public string ItemCountText => ItemCount switch
    {
        0 => Loc.T("Conn.Items.None"),
        1 => Loc.T("Conn.Items.One"),
        var n => Loc.F("Conn.Items.Many", n)
    };

    public string Subtitle => ItemCount switch
    {
        0 => Endpoint,
        1 => Loc.F("Conn.Subtitle.One", Endpoint),
        var n => Loc.F("Conn.Subtitle.Many", Endpoint, n)
    };

    private void RaiseState()
    {
        OnPropertyChanged(nameof(StateKind));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ShowDetail));
    }

    public event EventHandler? Opened;

    public event EventHandler? Closing;

    public void UpdateSettings(ConnectionSettings settings)
    {
        if (IsOpen) throw new InvalidOperationException(Loc.T("Conn.DisconnectBeforeEdit"));
        Settings = settings;
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(ProtocolBadge));
        OnPropertyChanged(nameof(ProtocolFamily));
    }

    public async Task ConnectAsync()
    {
        IsBusy = true;
        _lastAttemptFailed = false;
        try
        {
            await ConnectCheckingCertificateAsync();
            IsOpen = true;
            IsLinkUp = true;
            try
            {
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                Nodes.Clear();
                Nodes.Add(TagNodeViewModel.Message(this, Loc.F("Conn.BrowseUnavailable", ErrorText.Of(ex))));
            }
            Opened?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _lastAttemptFailed = true;
            Status = Loc.F("Conn.FailedStatus", ErrorText.Of(ex));
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Connects; if the OPC UA server presents a certificate that is not trusted, asks the user
    /// (trust always / only this time / reject) and, if accepted, tries once more.
    /// </summary>
    private async Task ConnectCheckingCertificateAsync()
    {
        try
        {
            await Driver.ConnectAsync(Settings);
        }
        catch (ServerCertificateException ex)
        {
            var choice = DialogService.AskServerCertificate(Name, ex);
            var cert = ex.Decision.Certificate;
            switch (choice)
            {
                case ServerCertificateChoice.TrustAlways:
                    OpcUaTrustList.Default.Trust(cert);
                    break;
                case ServerCertificateChoice.OnlyThisTime:
                    OpcUaTrustList.AllowOnce(cert);
                    break;
                case ServerCertificateChoice.Reject:
                    OpcUaTrustList.Default.Reject(cert);
                    throw;
                default:
                    throw;
            }
            await Driver.ConnectAsync(Settings);
        }
    }

    public async Task DisconnectAsync()
    {
        Closing?.Invoke(this, EventArgs.Empty);
        await Driver.DisconnectAsync();
        _lastAttemptFailed = false;
        IsOpen = false;
        IsLinkUp = false;
        Nodes.Clear();
    }

    public async Task RefreshAsync()
    {
        var roots = await Driver.BrowseAsync();
        Nodes.Clear();
        foreach (var node in roots)
            Nodes.Add(new TagNodeViewModel(node, this));
        IsExpanded = true;
    }

    private static void Ui(Action action) => Application.Current?.Dispatcher.InvokeAsync(action);
}
