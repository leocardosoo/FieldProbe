using FieldProbe.App.Localization;
using System.Windows;
using System.Windows.Controls;
using FieldProbe.App.ViewModels;
using System.Text.RegularExpressions;
using FieldProbe.Core;
using FieldProbe.Drivers.Mitsubishi;
using FieldProbe.Drivers.Modbus;
using FieldProbe.Drivers.Omron;

namespace FieldProbe.App.Views;

/// <summary>Creates or edits a user variable in a tree folder (S7 DB, Modbus area, Mitsubishi device, Omron area).</summary>
public partial class VariableDialog : Window
{
    private readonly ConnectionViewModel _connection;
    private readonly string _folderKey;   // empty = free address (the folder comes from the address)
    private readonly Func<string, bool> _nameInUse;
    private readonly bool _isModbus;
    private readonly bool _isMelsec;
    private readonly bool _isFins;
    private readonly McSeries _series;
    private readonly int? _dbSize;

    public VariableDialog(ConnectionViewModel connection, string folderKey, string folderTitle, CustomTag? existing,
        string addressHint, Func<string, bool> nameInUse)
    {
        InitializeComponent();
        _connection = connection;
        _folderKey = folderKey;
        _nameInUse = nameInUse;
        _isModbus = connection.Protocol.Contains("Modbus", StringComparison.OrdinalIgnoreCase);
        _isMelsec = connection.Protocol.StartsWith("Mitsubishi", StringComparison.OrdinalIgnoreCase);
        _isFins = connection.Protocol.StartsWith("Omron", StringComparison.OrdinalIgnoreCase);
        _series = MitsubishiDriver.ParseSeries(connection.Settings.GetOption("Series", MitsubishiDrivers.SeriesQ));
        _dbSize = FindDbSize(connection.Settings, folderKey);

        Title = existing is null ? Loc.T("VarDlg.AdicionarVariavel") : Loc.T("VarDlg.TitleEdit");
        SaveButton.Content = existing is null ? Loc.T("VarDlg.Adicionar") : Loc.T("VarDlg.Save");
        HeaderText.Text = folderKey.Length == 0 ? $"{Title} · {connection.Name}" : $"{Title} · {folderTitle}";
        SubHeaderText.Text = _isModbus
            ? Loc.T("VarDlg.Help.Modbus")
            : _isMelsec
                ? Loc.T("VarDlg.Help.Melsec") +
                  (_series == McSeries.IqF ? Loc.T("VarDlg.Help.MelsecIqF") : string.Empty)
            : _isFins
                ? Loc.T("VarDlg.Help.Fins")
                : Loc.T("VarDlg.Help.S7");
        if (_dbSize is int size && size > 0)
        {
            var limits = Loc.F("VarDlg.DbLimits", folderKey, size, size - 1);
            if (size >= 2) limits += Loc.F("VarDlg.DbLastInt", folderKey, size - 2);
            if (size >= 4) limits += Loc.F("VarDlg.DbLastReal", folderKey, size - 4);
            SubHeaderText.Text += "\n" + limits + ".";
        }

        TypeBox.ItemsSource = Enum.GetValues<DataType>().Where(t => t != DataType.Auto).ToArray();
        OrderBox.ItemsSource = Enum.GetValues<ByteOrder>();

        NameBox.Text = existing?.Name ?? string.Empty;
        AddressBox.Text = existing?.Address ?? addressHint;
        TypeBox.SelectedItem = existing?.DataType ?? (_isMelsec ? GuessMelsecType(addressHint) : _isFins ? GuessFinsType(addressHint) : GuessType(addressHint));
        OrderBox.SelectedItem = existing?.ByteOrder ?? ByteOrder.ABCD;
        LengthBox.Text = (existing is { Length: > 1 } ? existing.Length : 20).ToString();

        OrderLabel.Visibility = OrderBox.Visibility = _isModbus ? Visibility.Visible : Visibility.Collapsed;
        UpdateLength();
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    public CustomTag? Result { get; private set; }

    /// <summary>Likely type from the address format (DBX = Bool, DBW = Int16, DBD = Float32...).</summary>
    private static DataType GuessType(string address)
    {
        var a = address.ToUpperInvariant();
        if (a.Contains(".DBX") || a.StartsWith("CO:") || a.StartsWith("DI:") ||
            (a.Length > 1 && "MIQE".Contains(a[0]) && a.Contains('.') && !a.Contains("DB")))
            return DataType.Bool;
        if (a.Contains(".DBW") || a.StartsWith("MW") || a.StartsWith("IW") || a.StartsWith("QW")) return DataType.Int16;
        if (a.Contains(".DBB") || a.StartsWith("MB")) return DataType.Byte;
        if (a.StartsWith("HR:") || a.StartsWith("IR:")) return DataType.UInt16;
        return DataType.Float32;
    }

    /// <summary>Mitsubishi: bit for M/X/Y/B... and for D100.5; Int16 (GX Works default) for D/W/R/TN/CN/SD.</summary>
    private DataType GuessMelsecType(string address) =>
        McAddress.TryParse(address, _series, out var a) && (a!.Device.IsBit || a.IsWordBit) ? DataType.Bool : DataType.Int16;

    /// <summary>Omron: bit for addresses with ".bit" (D100.05, 0.00); Int16 for words.</summary>
    private static DataType GuessFinsType(string address) =>
        FinsAddress.TryParse(address, out var a) && a!.IsBit ? DataType.Bool : DataType.Int16;

    private void TypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateLength();

    private void UpdateLength()
    {
        var isString = TypeBox.SelectedItem is DataType.String;
        LengthLabel.Visibility = LengthBox.Visibility = isString ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Builds the variable from the fields; returns null and shows the error if something is invalid.</summary>
    private CustomTag? BuildTag(bool checkName)
    {
        ErrorText.Text = string.Empty;
        var name = NameBox.Text.Trim();
        var address = AddressBox.Text.Trim();
        var type = TypeBox.SelectedItem is DataType t ? t : DataType.Float32;

        if (checkName && name.Length == 0) return Fail(Loc.T("VarDlg.NameRequired"));
        if (address.Length == 0) return Fail(Loc.T("ItemDlg.AddressRequired"));

        // Free address: the folder is found from the address (DB12.DBD0 -> DB12, M10.0 -> M, HR:100 -> HR)
        var folder = _folderKey.Length > 0 ? _folderKey : FolderFromAddress(address);
        if (folder is null)
            return Fail(_isModbus
                ? Loc.T("VarDlg.Invalid.Modbus")
                : _isMelsec
                    ? Loc.T("VarDlg.Invalid.Melsec") +
                      (_series == McSeries.IqF ? Loc.T("VarDlg.Invalid.MelsecIqF") : ".")
                    : _isFins
                        ? Loc.T("VarDlg.Invalid.Fins")
                        : Loc.T("VarDlg.Invalid.S7"));
        if (checkName && _nameInUse(name)) return Fail(Loc.F("VarDlg.NameInUse", name, folder));

        // Mitsubishi: the address must be valid and in the same folder (D100 in folder D, M10 in folder M...)
        if (_isMelsec && _folderKey.Length > 0)
        {
            var addressFolder = FolderFromAddress(address);
            if (addressFolder is null) return Fail(Loc.F("VarDlg.Invalid.MelsecShort", address));
            if (!string.Equals(addressFolder, _folderKey, StringComparison.OrdinalIgnoreCase))
                return Fail(Loc.F("VarDlg.WrongFolder", address, addressFolder, _folderKey));
            if (type == DataType.String && McAddress.TryParse(address, _series, out var stringAddress) && (stringAddress!.Device.IsBit || stringAddress.IsWordBit))
                return Fail(Loc.T("VarDlg.StringWordsMelsec"));
        }

        // Omron: the address must be valid and in the same folder (D100 in folder D, 0.00 in folder CIO...)
        if (_isFins && _folderKey.Length > 0)
        {
            var addressFolder = FolderFromAddress(address);
            if (addressFolder is null) return Fail(Loc.F("VarDlg.Invalid.FinsShort", address));
            if (!string.Equals(addressFolder, _folderKey, StringComparison.OrdinalIgnoreCase))
                return Fail(Loc.F("VarDlg.WrongFolder", address, addressFolder, _folderKey));
            if (type == DataType.String && FinsAddress.TryParse(address, out var finsString) && finsString!.IsBit)
                return Fail(Loc.T("VarDlg.StringWordsFins"));
        }

        // A DB variable must be in that DB
        if (_folderKey.StartsWith("DB", StringComparison.OrdinalIgnoreCase) &&
            !address.StartsWith(_folderKey + ".", StringComparison.OrdinalIgnoreCase))
            return Fail(Loc.F("VarDlg.MustBeInDb", _folderKey));

        var length = 1;
        if (type == DataType.String && (!int.TryParse(LengthBox.Text.Trim(), out length) || length is < 1 or > 254))
            return Fail(Loc.T("VarDlg.StringLength") + (_isMelsec || _isFins ? Loc.T("VarDlg.StringPerWord") : string.Empty));

        // Known DB size (Find DBs): warns before reading if the address goes past the end
        if (_dbSize is int dbSize && DbRange(address, type, length) is { } range && range.Start + range.Bytes > dbSize)
            return Fail(Loc.F("VarDlg.PastDbEnd1", _folderKey, dbSize, dbSize - 1) +
                        Loc.F("VarDlg.PastDbEnd2", address, type, range.Start, range.Start + range.Bytes - 1) +
                        (dbSize >= 4 ? Loc.F("VarDlg.PastDbEnd3", _folderKey, dbSize - 4) : string.Empty));

        var order = _isModbus && OrderBox.SelectedItem is ByteOrder o ? o : ByteOrder.ABCD;
        return new CustomTag(folder, name.Length > 0 ? name : address, address, type, order, length);

        CustomTag? Fail(string message)
        {
            ErrorText.Text = message;
            return null;
        }
    }

    /// <summary>Tree folder the address fits in, or null if the address is not recognized.</summary>
    private string? FolderFromAddress(string address)
    {
        if (_isMelsec) return McAddress.FolderOf(address, _series);
        if (_isFins) return FinsAddress.FolderOf(address);

        if (_isModbus)
        {
            try
            {
                return ModbusAddress.Prefix(ModbusAddress.Parse(address).Area);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        var a = address.Trim().ToUpperInvariant();
        var db = Regex.Match(a, @"^DB(\d+)\.DB[XBWD]\d+");
        if (db.Success && int.TryParse(db.Groups[1].Value, out var number) && number > 0) return $"DB{number}";
        if (Regex.IsMatch(a, @"^M[BWD]?\d+(\.[0-7])?$")) return "M";
        if (Regex.IsMatch(a, @"^[IE][BWD]?\d+(\.[0-7])?$")) return "I";
        if (Regex.IsMatch(a, @"^[QA][BWD]?\d+(\.[0-7])?$")) return "Q";
        return null;
    }

    /// <summary>DB size stored by "Find DBs" (DbSizes option = "1:48,2:20"), if any.</summary>
    private static int? FindDbSize(ConnectionSettings settings, string folderKey)
    {
        if (!folderKey.StartsWith("DB", StringComparison.OrdinalIgnoreCase) || !int.TryParse(folderKey[2..], out var db)) return null;
        if (!settings.Options.TryGetValue("DbSizes", out var text)) return null;
        foreach (var pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out var n) && n == db && int.TryParse(parts[1], out var size))
                return size;
        }
        return null;
    }

    /// <summary>First byte and byte count of a DB address (DBX/DBB/DBW/DBD). Null if not recognized.</summary>
    private static (int Start, int Bytes)? DbRange(string address, DataType type, int length)
    {
        var dot = address.IndexOf('.');
        if (dot < 0 || address.Length < dot + 5) return null;
        var kind = address.Substring(dot + 1, 3).ToUpperInvariant();
        var rest = address[(dot + 4)..];
        var number = rest.Split('.')[0];
        if (!int.TryParse(number, out var start)) return null;

        var bytes = type switch
        {
            DataType.String => length + 2,
            DataType.Float64 or DataType.Int64 => 8,
            _ => kind switch { "DBX" or "DBB" => 1, "DBW" => 2, "DBD" => 4, _ => 0 }
        };
        return bytes == 0 ? null : (start, bytes);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        var tag = BuildTag(checkName: false);
        if (tag is null) return;
        if (!_connection.IsOpen)
        {
            TestText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            TestText.Text = Loc.T("VarDlg.ConnectToTest");
            return;
        }

        TestButton.IsEnabled = false;
        TestText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
        TestText.Text = Loc.T("VarDlg.Reading");
        try
        {
            var value = await _connection.Driver.ReadAsync(tag.ToAddress());
            var ok = value.Quality == Quality.Good;
            TestText.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "GoodBrush" : "BadBrush");
            TestText.Text = ok ? $"✔ {FormatValue(value.Value)}" : $"✖ {value.Error}";
        }
        catch (Exception ex)
        {
            TestText.Foreground = (System.Windows.Media.Brush)FindResource("BadBrush");
            TestText.Text = $"✖ {FieldProbe.Core.ErrorText.Of(ex)}";
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private static string FormatValue(object? value) => value switch
    {
        null => Loc.T("Common.Null"),
        float f => f.ToString("0.###"),
        double d => d.ToString("0.###"),
        _ => value.ToString() ?? string.Empty
    };

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var tag = BuildTag(checkName: true);
        if (tag is null) return;
        Result = tag;
        DialogResult = true;
    }
}
