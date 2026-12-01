using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace FieldProbe.App.Hmi;

/// <summary>
/// Angle (degrees) → RotateTransform around point 60,60 (gauge needle).
/// Binding the whole RenderTransform avoids the "governing FrameworkElement" warning for bindings inside transforms.
/// </summary>
public sealed class NeedleRotateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new RotateTransform(value is double angle ? angle : 0, 60, 60);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Fraction 0..1 → vertical ScaleTransform (tank level).</summary>
public sealed class FractionScaleYConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new ScaleTransform(1, value is double fraction ? fraction : 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
