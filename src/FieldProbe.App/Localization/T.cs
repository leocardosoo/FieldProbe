using System.Windows.Data;
using System.Windows.Markup;

namespace FieldProbe.App.Localization;

/// <summary>
/// Translated text in XAML: <c>Text="{l:T Main.Menu.File}"</c>.
/// Becomes a binding to <see cref="Loc.Instance"/>, so the text changes immediately when the language is switched.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class T : MarkupExtension
{
    public T()
    {
    }

    public T(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
