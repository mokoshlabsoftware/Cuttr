using System.Windows.Markup;

namespace Cuttr.App;

/// <summary>XAML equivalent of L.With/L.Set; returns a live binding, not a startup snapshot.</summary>
public sealed class LocExtension(string id) : MarkupExtension
{
    public string Id { get; } = id;
    public override object ProvideValue(IServiceProvider serviceProvider) => L.Binding(Id).ProvideValue(serviceProvider);
}
