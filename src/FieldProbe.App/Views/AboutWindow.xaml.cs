using FieldProbe.App.Localization;
using System.IO;
using System.Windows;
using FieldProbe.App.Services;

namespace FieldProbe.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = Loc.F("About.Version", AppInfo.Version);
        CopyrightText.Text = AppInfo.Copyright;

        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        NoticesText.Text = File.Exists(notices)
            ? File.ReadAllText(notices)
            : Loc.T("About.NoticesMissing");
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
