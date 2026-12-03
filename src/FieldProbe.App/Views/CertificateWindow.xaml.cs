using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using FieldProbe.App.Localization;
using FieldProbe.Core;
using FieldProbe.Core.Security;
using FieldProbe.Drivers.OpcUa;
using Microsoft.Win32;

namespace FieldProbe.App.Views;

/// <summary>
/// Tools › Certificate generator: self-signed certificates for OPC UA, TLS (MQTT/HTTPS) and code signing,
/// to install FieldProbe (or a server) on a machine without depending on another tool.
/// </summary>
public partial class CertificateWindow : Window
{
    private sealed record Choice<T>(T Value, string Title);

    private string? _lastFolder;
    private string _lastDefaultName = string.Empty;

    public CertificateWindow()
    {
        InitializeComponent();

        PurposeBox.ItemsSource = new[]
        {
            new Choice<CertificatePurpose>(CertificatePurpose.OpcUaApplication, Loc.T("Cert.TipoOpcUa")),
            new Choice<CertificatePurpose>(CertificatePurpose.TlsServer, Loc.T("Cert.TipoTlsServidor")),
            new Choice<CertificatePurpose>(CertificatePurpose.TlsClient, Loc.T("Cert.TipoTlsCliente")),
            new Choice<CertificatePurpose>(CertificatePurpose.CodeSigning, Loc.T("Cert.TipoAssinatura"))
        };
        KeySizeBox.ItemsSource = CertificateGenerator.KeySizes.Select(k => $"RSA {k} bits").ToList();
        KeySizeBox.SelectedIndex = 0;
        ValidityBox.ItemsSource = new[] { 1, 2, 5, 10, 20 }.Select(y => new Choice<int>(y, Loc.F("Cert.Anos", y))).ToList();
        ValidityBox.SelectedIndex = 2;

        var host = Dns.GetHostName();
        DnsBox.Text = string.Join(", ", HostNames(host));
        IpBox.Text = string.Join(", ", LocalIPv4());
        FolderBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FieldProbe", "Certificados");

        PurposeBox.SelectedIndex = 0;
        UseInFieldProbeBox.IsChecked = true;
    }

    private CertificatePurpose Purpose => ((Choice<CertificatePurpose>)PurposeBox.SelectedItem).Value;

    private bool UseInFieldProbe => Purpose == CertificatePurpose.OpcUaApplication && UseInFieldProbeBox.IsChecked == true;

    private static string DefaultCommonName(CertificatePurpose purpose) => purpose switch
    {
        CertificatePurpose.TlsServer => Dns.GetHostName(),
        CertificatePurpose.CodeSigning => "FieldProbe Code Signing",
        _ => "FieldProbe"
    };

    private void Purpose_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PurposeBox.SelectedItem is null) return;
        var purpose = Purpose;
        PurposeHelp.Text = purpose switch
        {
            CertificatePurpose.OpcUaApplication => Loc.T("Cert.AjudaOpcUa"),
            CertificatePurpose.TlsServer => Loc.T("Cert.AjudaTlsServidor"),
            CertificatePurpose.TlsClient => Loc.T("Cert.AjudaTlsCliente"),
            _ => Loc.T("Cert.AjudaAssinatura")
        };

        // Only replaces the name if the user did not type their own
        if (CommonNameBox.Text.Length == 0 || CommonNameBox.Text == _lastDefaultName)
            CommonNameBox.Text = DefaultCommonName(purpose);
        _lastDefaultName = DefaultCommonName(purpose);

        var opcUa = purpose == CertificatePurpose.OpcUaApplication;
        var san = purpose != CertificatePurpose.CodeSigning;
        UseInFieldProbeBox.Visibility = opcUa ? Visibility.Visible : Visibility.Collapsed;
        UriLabel.Visibility = UriBox.Visibility = opcUa ? Visibility.Visible : Visibility.Collapsed;
        foreach (var element in new FrameworkElement[] { DnsLabel, DnsBox, IpLabel, IpBox, SanHelp })
            element.Visibility = san ? Visibility.Visible : Visibility.Collapsed;
        ApplyFieldProbeLock();
    }

    private void UseInFieldProbe_Changed(object sender, RoutedEventArgs e) => ApplyFieldProbeLock();

    /// <summary>The OPC UA stack only accepts CN=FieldProbe, DC=HOST and urn:HOST:FieldProbe: these fields are locked.</summary>
    private void ApplyFieldProbeLock()
    {
        if (PurposeBox.SelectedItem is null) return;
        var locked = UseInFieldProbe;
        if (locked)
        {
            CommonNameBox.Text = "FieldProbe";
            OrganizationBox.Text = string.Empty;
            UriBox.Text = OpcUaCertificateStore.ApplicationUri;
            var host = Dns.GetHostName();
            var names = CertificateGenerator.SplitList(DnsBox.Text).ToList();
            if (!names.Contains(host, StringComparer.OrdinalIgnoreCase)) names.Insert(0, host);
            else names = names.OrderBy(n => !string.Equals(n, host, StringComparison.OrdinalIgnoreCase)).ToList();
            DnsBox.Text = string.Join(", ", names); // the first name is the DC of the subject
        }
        else if (Purpose == CertificatePurpose.OpcUaApplication && UriBox.Text.Length == 0)
        {
            UriBox.Text = OpcUaCertificateStore.ApplicationUri;
        }
        CommonNameBox.IsReadOnly = OrganizationBox.IsReadOnly = UriBox.IsReadOnly = locked;
        OrganizationBox.IsEnabled = !locked;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("Cert.EscolherPasta") };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        ResultText.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");

        // ----- Validation -----
        var purpose = Purpose;
        var commonName = CommonNameBox.Text.Trim();
        if (commonName.Length == 0) { ResultText.Text = Loc.T("Cert.ErroNome"); return; }

        string? uri = null;
        if (purpose == CertificatePurpose.OpcUaApplication)
        {
            uri = UriBox.Text.Trim();
            if (!Uri.TryCreate(uri, UriKind.Absolute, out _)) { ResultText.Text = Loc.T("Cert.ErroUri"); return; }
        }

        var dns = purpose == CertificatePurpose.CodeSigning ? Array.Empty<string>() : CertificateGenerator.SplitList(DnsBox.Text);
        var ips = new List<IPAddress>();
        if (purpose != CertificatePurpose.CodeSigning)
        {
            foreach (var text in CertificateGenerator.SplitList(IpBox.Text))
            {
                if (!IPAddress.TryParse(text, out var ip)) { ResultText.Text = Loc.F("Cert.ErroIp", text); return; }
                ips.Add(ip);
            }
        }

        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0) { ResultText.Text = Loc.T("Cert.ErroPasta"); return; }
        if (PasswordBox.Password != ConfirmBox.Password) { ResultText.Text = Loc.T("Cert.ErroSenha"); return; }
        var password = PasswordBox.Password;

        var info = new CertificateRequestInfo(purpose, commonName,
            string.IsNullOrWhiteSpace(OrganizationBox.Text) ? null : OrganizationBox.Text.Trim(),
            uri, dns, ips,
            ((Choice<int>)ValidityBox.SelectedItem).Value,
            CertificateGenerator.KeySizes[KeySizeBox.SelectedIndex]);
        var useInFieldProbe = UseInFieldProbe;
        var installWindows = InstallWindowsBox.IsChecked == true;
        var baseName = $"{commonName}-{purpose switch
        {
            CertificatePurpose.OpcUaApplication => "opcua",
            CertificatePurpose.TlsServer => "tls-server",
            CertificatePurpose.TlsClient => "tls-client",
            _ => "codesign"
        }}";

        // ----- Generation (RSA 4096 can take a few seconds: off the UI thread) -----
        GenerateButton.IsEnabled = false;
        ResultText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        ResultText.Text = Loc.T("Cert.Gerando");
        try
        {
            var lines = await Task.Run(() =>
            {
                using var cert = CertificateGenerator.Create(info);
                var files = CertificateGenerator.Export(cert, folder, baseName, password);
                var result = new List<string>
                {
                    Loc.F("Cert.Gerado", cert.Thumbprint, cert.NotAfter.ToString("d", Loc.Culture)),
                    Loc.F("Cert.Arquivos", Path.GetDirectoryName(files.Pfx),
                        string.Join(", ", new[] { files.Pfx, files.Der, files.CertificatePem, files.PrivateKeyPem }.Select(Path.GetFileName)))
                };
                if (string.IsNullOrEmpty(password)) result.Add(Loc.T("Cert.AvisoSemSenha"));
                if (useInFieldProbe)
                {
                    var backup = OpcUaCertificateStore.Install(cert);
                    result.Add(backup is null ? Loc.T("Cert.InstaladoFieldProbe") : Loc.F("Cert.InstaladoFieldProbeBackup", backup));
                    result.Add(Loc.T("Cert.ConfiarNoServidor"));
                }
                if (installWindows)
                {
                    CertificateGenerator.InstallInCurrentUserStore(cert);
                    result.Add(Loc.T("Cert.InstaladoWindows"));
                }
                _lastFolder = Path.GetDirectoryName(files.Pfx);
                return result;
            });
            ResultText.SetResourceReference(TextBlock.ForegroundProperty, "GoodBrush");
            ResultText.Text = string.Join(Environment.NewLine, lines);
            OpenFolderButton.IsEnabled = _lastFolder is not null;
        }
        catch (Exception ex)
        {
            ResultText.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");
            ResultText.Text = Loc.F("Status.Error", ErrorText.Of(ex));
        }
        finally
        {
            GenerateButton.IsEnabled = true;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_lastFolder is not null && Directory.Exists(_lastFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastFolder}\"") { UseShellExecute = true });
    }

    /// <summary>Saves the public part of the certificate FieldProbe uses today, to put in the OPC UA server's trusted list.</summary>
    private void ExportCurrent_Click(object sender, RoutedEventArgs e)
    {
        using var current = OpcUaCertificateStore.GetCurrent();
        if (current is null)
        {
            MessageBox.Show(this, Loc.T("Cert.SemCertificadoAtual"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = Loc.T("Cert.ExportarAtual"),
            FileName = $"FieldProbe-{Dns.GetHostName()}.der",
            Filter = Loc.T("Cert.FiltroDer"),
            InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, current.Export(X509ContentType.Cert));
            ResultText.SetResourceReference(TextBlock.ForegroundProperty, "GoodBrush");
            ResultText.Text = Loc.F("Cert.AtualExportado", dialog.FileName, current.Thumbprint, current.NotAfter.ToString("d", Loc.Culture))
                              + Environment.NewLine + Loc.T("Cert.ConfiarNoServidor");
            _lastFolder = Path.GetDirectoryName(dialog.FileName);
            OpenFolderButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ResultText.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");
            ResultText.Text = Loc.F("Status.Error", ErrorText.Of(ex));
        }
    }

    private static IEnumerable<string> HostNames(string host)
    {
        yield return host;
        string? fqdn = null;
        try { fqdn = Dns.GetHostEntry(host).HostName; } catch (Exception) { /* no DNS: hostname only */ }
        if (fqdn is not null && !fqdn.Equals(host, StringComparison.OrdinalIgnoreCase)) yield return fqdn;
        yield return "localhost";
    }

    private static IEnumerable<string> LocalIPv4()
    {
        var ips = new List<string>();
        try
        {
            ips.AddRange(NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal)) // APIPA: no DHCP, useless in a certificate
                .Select(a => a.Address.ToString()));
        }
        catch (NetworkInformationException) { /* no interfaces available */ }
        ips.Add("127.0.0.1");
        return ips.Distinct();
    }
}
