using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using FieldProbe.App.Localization;
using FieldProbe.Core;
using FieldProbe.Drivers.OpcUa;
using Microsoft.Win32;

namespace FieldProbe.App.Views;

/// <summary>
/// Tools › OPC UA certificates: trusted and rejected server certificates, and FieldProbe's own certificate.
/// </summary>
public partial class CertificateManagerWindow : Window
{
    private readonly OpcUaTrustList _trustList = OpcUaTrustList.Default;

    public CertificateManagerWindow()
    {
        InitializeComponent();
        Reload();
    }

    /// <summary>A certificate as a grid row.</summary>
    public sealed class CertificateRow
    {
        public CertificateRow(X509Certificate2 certificate)
        {
            Certificate = certificate;
            var days = OpcUaTrustList.DaysToExpiry(certificate);
            (State, StateText) = DateTime.Now < certificate.NotBefore
                ? ("Critical", Loc.T("SrvCert.AindaNaoValido"))
                : days < 0
                    ? ("Critical", Loc.T("SrvCert.Vencido"))
                    : days <= OpcUaTrustList.ExpiryWarningDays
                        ? ("Warning", Loc.F("SrvCert.VenceEmDias", days))
                        : ("Ok", Loc.T("CertMgr.Valido"));
        }

        public X509Certificate2 Certificate { get; }
        public string Name => OpcUaTrustList.DisplayName(Certificate);
        public string ApplicationUri => OpcUaTrustList.ApplicationUri(Certificate) ?? "-";
        public string NotAfter => Certificate.NotAfter.ToString("d", Loc.Culture);
        public string Thumbprint => OpcUaTrustList.FormatThumbprint(Certificate.Thumbprint)[..23] + "…";
        public string State { get; }
        public string StateText { get; }
    }

    private void Reload()
    {
        TrustedGrid.ItemsSource = _trustList.Trusted().Select(c => new CertificateRow(c)).ToList();
        RejectedGrid.ItemsSource = _trustList.Rejected().Select(c => new CertificateRow(c)).ToList();
        TrustedTab.Header = Loc.F("CertMgr.ConfiaveisN", TrustedGrid.Items.Count);
        RejectedTab.Header = Loc.F("CertMgr.RecusadosN", RejectedGrid.Items.Count);
        LoadOwn();
        UpdateButtons();
    }

    private void LoadOwn()
    {
        OwnGrid.Children.Clear();
        OwnGrid.RowDefinitions.Clear();
        using var own = OpcUaCertificateStore.GetCurrent();
        OwnEmptyText.Visibility = own is null ? Visibility.Visible : Visibility.Collapsed;
        OwnExportButton.IsEnabled = own is not null;
        if (own is null) return;

        foreach (var (label, value, bad) in ServerCertificateDialog.Describe(own))
        {
            var row = OwnGrid.RowDefinitions.Count;
            OwnGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, Margin = new Thickness(0, 3, 8, 3) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetRow(name, row);
            OwnGrid.Children.Add(name);
            var text = new TextBox
            {
                Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0), Margin = new Thickness(0, 3, 0, 3)
            };
            text.SetResourceReference(TextBox.ForegroundProperty, bad ? "BadBrush" : "TextBrush");
            if (label.StartsWith("SHA", StringComparison.Ordinal)) text.SetResourceReference(FontFamilyProperty, "MonoFont");
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            OwnGrid.Children.Add(text);
        }
    }

    private X509Certificate2? Selected(DataGrid grid) => (grid.SelectedItem as CertificateRow)?.Certificate;

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        var trusted = Selected(TrustedGrid) is not null;
        TrustedRejectButton.IsEnabled = TrustedRemoveButton.IsEnabled = TrustedExportButton.IsEnabled = trusted;
        var rejected = Selected(RejectedGrid) is not null;
        RejectedTrustButton.IsEnabled = RejectedRemoveButton.IsEnabled = rejected;
    }

    /// <summary>Runs an action on the lists, shows the result and reloads.</summary>
    private void Run(Action action, string done)
    {
        try
        {
            action();
            StatusText.Text = done;
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.F("Status.Error", ErrorText.Of(ex));
        }
        Reload();
    }

    // ----- Trusted -----

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Loc.T("CertMgr.Importar"), Filter = Loc.T("CertMgr.FiltroCertificados"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var count = 0;
        Run(() =>
        {
            foreach (var file in dialog.FileNames)
            {
                using var cert = new X509Certificate2(file);
                _trustList.Trust(cert);
                count++;
            }
        }, Loc.F("CertMgr.Importados", dialog.FileNames.Length));
        if (count < dialog.FileNames.Length) StatusText.Text += " " + Loc.F("CertMgr.ImportadosParcial", count);
    }

    private void TrustedReject_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(TrustedGrid) is not { } cert) return;
        Run(() => _trustList.Reject(cert), Loc.F("CertMgr.Recusado", OpcUaTrustList.DisplayName(cert)));
    }

    private void TrustedRemove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(TrustedGrid) is not { } cert) return;
        if (MessageBox.Show(this, Loc.F("CertMgr.ConfirmarRemover", OpcUaTrustList.DisplayName(cert)), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Run(() => _trustList.Remove(cert), Loc.F("CertMgr.Removido", OpcUaTrustList.DisplayName(cert)));
    }

    private void TrustedExport_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(TrustedGrid) is { } cert) Export(cert);
    }

    // ----- Rejected -----

    private void RejectedTrust_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(RejectedGrid) is not { } cert) return;
        Run(() => _trustList.Trust(cert), Loc.F("CertMgr.Confiado", OpcUaTrustList.DisplayName(cert)));
    }

    private void RejectedRemove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(RejectedGrid) is not { } cert) return;
        Run(() => _trustList.Remove(cert), Loc.F("CertMgr.Removido", OpcUaTrustList.DisplayName(cert)));
    }

    // ----- Own certificate -----

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        new CertificateWindow { Owner = this }.ShowDialog();
        Reload();
    }

    private void OwnExport_Click(object sender, RoutedEventArgs e)
    {
        using var own = OpcUaCertificateStore.GetCurrent();
        if (own is not null) Export(own, $"FieldProbe-{System.Net.Dns.GetHostName()}.der");
    }

    private void Export(X509Certificate2 cert, string? fileName = null)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("CertMgr.Exportar"),
            FileName = fileName ?? Core.Security.CertificateGenerator.SafeFileName(OpcUaTrustList.DisplayName(cert)) + ".der",
            Filter = Loc.T("Cert.FiltroDer")
        };
        if (dialog.ShowDialog(this) != true) return;
        Run(() => File.WriteAllBytes(dialog.FileName, cert.Export(X509ContentType.Cert)), Loc.F("CertMgr.Exportado", dialog.FileName));
    }

    // ----- Folders -----

    private void OpenTrustedFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_trustList.TrustedFolder);

    private void OpenRejectedFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_trustList.RejectedFolder);

    private void OpenOwnFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(Path.Combine(_trustList.PkiPath, "own"));

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
