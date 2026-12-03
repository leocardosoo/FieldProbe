using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using FieldProbe.App.Localization;
using FieldProbe.Drivers.OpcUa;

namespace FieldProbe.App.Views;

public enum ServerCertificateChoice
{
    Cancel,
    TrustAlways,
    OnlyThisTime,
    Reject
}

/// <summary>
/// Shown when an OPC UA server presents a certificate that is not trusted: unknown, changed, expired or rejected.
/// The user checks the data (ideally comparing the thumbprint with the one shown on the server) and decides.
/// </summary>
public partial class ServerCertificateDialog : Window
{
    public ServerCertificateDialog(string connectionName, ServerCertificateException error)
    {
        InitializeComponent();
        var d = error.Decision;
        var cert = d.Certificate;

        HeadlineText.Text = d.Status switch
        {
            ServerCertificateStatus.Changed => Loc.T("SrvCert.TituloMudou"),
            ServerCertificateStatus.Expired => Loc.T("SrvCert.TituloVencido"),
            ServerCertificateStatus.Rejected => Loc.T("SrvCert.TituloRecusado"),
            _ => Loc.T("SrvCert.TituloDesconhecido")
        };
        ExplanationText.Text = d.Status switch
        {
            ServerCertificateStatus.Changed => Loc.T("SrvCert.ExplicaMudou"),
            ServerCertificateStatus.Expired => Loc.T("SrvCert.ExplicaVencido"),
            ServerCertificateStatus.Rejected => Loc.T("SrvCert.ExplicaRecusado"),
            _ => Loc.T("SrvCert.ExplicaDesconhecido")
        };
        if (d.Status is ServerCertificateStatus.Changed or ServerCertificateStatus.Expired)
            HeadlineText.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");

        Fill(DetailsGrid, new (string, string, bool)[]
        {
            (Loc.T("SrvCert.Conexao"), connectionName, false),
            ("Endpoint", error.EndpointUrl, false)
        }.Concat(Describe(cert)));

        if (d.Previous is { } previous)
        {
            PreviousCard.Visibility = Visibility.Visible;
            Fill(PreviousGrid, Describe(previous));
        }

        // Trusting an expired certificate "always" would not help: it keeps being refused while expired
        TrustButton.Visibility = d.Status == ServerCertificateStatus.Expired ? Visibility.Collapsed : Visibility.Visible;
        RejectButton.Visibility = d.Status == ServerCertificateStatus.Rejected ? Visibility.Collapsed : Visibility.Visible;
        if (d.Status == ServerCertificateStatus.Rejected) TrustButton.Content = Loc.T("SrvCert.MoverParaConfiaveis");

        // Changed certificate: the safe choice (Cancel) is the default
        (d.Status == ServerCertificateStatus.Changed ? CancelButton : (Button)TrustButton).Focus();
    }

    public ServerCertificateChoice Choice { get; private set; } = ServerCertificateChoice.Cancel;

    /// <summary>Lines describing a certificate: name, URI, issuer, validity and thumbprints.</summary>
    internal static IEnumerable<(string Label, string Value, bool Bad)> Describe(X509Certificate2 cert)
    {
        yield return (Loc.T("SrvCert.Nome"), OpcUaTrustList.DisplayName(cert), false);
        yield return (Loc.T("SrvCert.Aplicacao"), OpcUaTrustList.ApplicationUri(cert) ?? "-", false);
        yield return (Loc.T("SrvCert.Emissor"), OpcUaTrustList.IsSelfSigned(cert) ? Loc.T("SrvCert.Autoassinado") : cert.Issuer, false);
        yield return (Loc.T("SrvCert.Validade"), ValidityText(cert), !OpcUaTrustList.IsValidNow(cert));
        yield return ("SHA-1", OpcUaTrustList.FormatThumbprint(cert.Thumbprint), false);
        yield return ("SHA-256", OpcUaTrustList.FormatThumbprint(cert.GetCertHashString(HashAlgorithmName.SHA256)), false);
    }

    internal static string ValidityText(X509Certificate2 cert)
    {
        var range = $"{cert.NotBefore.ToString("d", Loc.Culture)} → {cert.NotAfter.ToString("d", Loc.Culture)}";
        var days = OpcUaTrustList.DaysToExpiry(cert);
        if (DateTime.Now < cert.NotBefore) return $"{range}  ·  {Loc.T("SrvCert.AindaNaoValido")}";
        if (days < 0) return $"{range}  ·  {Loc.T("SrvCert.Vencido")}";
        if (days <= OpcUaTrustList.ExpiryWarningDays) return $"{range}  ·  {Loc.F("SrvCert.VenceEmDias", days)}";
        return range;
    }

    private static void Fill(Grid grid, IEnumerable<(string Label, string Value, bool Bad)> lines)
    {
        foreach (var (label, value, bad) in lines)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var name = new TextBlock { Text = label, Margin = new Thickness(0, 3, 8, 3) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetRow(name, row);
            grid.Children.Add(name);

            // TextBox read-only: lets the user select and copy the thumbprint to compare it with the server's
            var text = new TextBox
            {
                Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0), Margin = new Thickness(0, 3, 0, 3)
            };
            if (label.StartsWith("SHA", StringComparison.Ordinal)) text.SetResourceReference(FontFamilyProperty, "MonoFont");
            text.SetResourceReference(TextBox.ForegroundProperty, bad ? "BadBrush" : "TextBrush");
            if (bad) text.FontWeight = FontWeights.SemiBold;
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
        }
    }

    private void Trust_Click(object sender, RoutedEventArgs e) => Finish(ServerCertificateChoice.TrustAlways);

    private void Once_Click(object sender, RoutedEventArgs e) => Finish(ServerCertificateChoice.OnlyThisTime);

    private void Reject_Click(object sender, RoutedEventArgs e) => Finish(ServerCertificateChoice.Reject);

    private void Finish(ServerCertificateChoice choice)
    {
        Choice = choice;
        DialogResult = true;
    }
}
