using FieldProbe.App.Localization;
using System.Windows;
using System.Windows.Input;
using FieldProbe.Core;
using FieldProbe.Core.Codec;

namespace FieldProbe.App.Views;

/// <summary>Lê os registradores brutos e mostra todas as interpretações possíveis.</summary>
public partial class TypeDetectorWindow : Window
{
    private readonly IRegisterInspector _inspector;
    private readonly string _address;

    public TypeDetectorWindow(IRegisterInspector inspector, string address, string title)
    {
        InitializeComponent();
        _inspector = inspector;
        _address = address;
        HeaderText.Text = Loc.F("TypeDet.Header", title);
        Loaded += async (_, _) => await LoadAsync();
    }

    public TypeInterpretation? Selected { get; private set; }

    private async Task LoadAsync()
    {
        StatusText.Text = Loc.T("TypeDet.Reading");
        RawText.Text = string.Empty;
        ResultsGrid.ItemsSource = null;

        try
        {
            ushort[]? registers = null;
            foreach (var count in new[] { 4, 2, 1 })
            {
                try
                {
                    registers = await _inspector.ReadRawRegistersAsync(_address, count);
                    break;
                }
                catch (Exception) when (count > 1)
                {
                    // perto do fim da área o device pode recusar 4 registradores: tenta menos
                }
            }

            var regs = registers!;
            RawText.Text = Loc.T("TypeDet.Raw") + string.Join("   ", regs.Select((r, i) => $"[{i}] {r}  (0x{r:X4})"));

            var items = TypeDetector.Interpret(regs).OrderByDescending(x => x.Plausible).ToList();
            ResultsGrid.ItemsSource = items;
            StatusText.Text = Loc.F("TypeDet.Plausible", items.Count(x => x.Plausible), items.Count, DateTime.Now);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.F("TypeDet.ReadFailed", ErrorText.Of(ex));
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not TypeInterpretation selected)
        {
            StatusText.Text = Loc.T("TypeDet.SelectRow");
            return;
        }
        Selected = selected;
        DialogResult = true;
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is TypeInterpretation) Use_Click(sender, e);
    }
}
