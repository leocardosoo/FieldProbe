using System.Windows.Data;
using System.Windows.Markup;

namespace FieldProbe.App.Localization;

/// <summary>
/// Texto traduzido no XAML: <c>Text="{l:T Main.Menu.File}"</c>.
/// Vira um binding para <see cref="Loc.Instance"/>, então o texto muda na hora quando o idioma é trocado.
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
