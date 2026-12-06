using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;

namespace Cuttr.App;

/// <summary>Opaque CSV IDs with live WPF bindings. User data remains ordinary strings.</summary>
internal static class L
{
    private static readonly LocalizationCatalog catalog = LocalizationCatalog.LoadEmbedded();
    private static readonly ConditionalWeakTable<string, Translation> values = new();
    private static readonly List<WeakReference<Translation>> live = [];
    private static readonly object gate = new();
    private static int createdSinceSweep;
    private static readonly Dictionary<(Type, string), DependencyProperty?> properties = [];
    internal static SupportedLanguage Language { get; private set; } = SupportedLanguages.All[0];

    internal sealed class Translation(Func<string> render, Func<string> invariant) : INotifyPropertyChanged
    {
        internal string Invariant => invariant();
        public string Text
        {
            get
            {
                var text = new string(render().ToCharArray());
                if (text.Length > 0) values.Add(text, this);
                return text;
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Text)));
    }
    private static string Value(Func<string> render, Func<string> invariant)
    {
        var translation = new Translation(render, invariant);
        // A unique reference is essential: a user's identical text must never become localized.
        lock (gate)
        {
            if (++createdSinceSweep >= 1024)
            { live.RemoveAll(w => !w.TryGetTarget(out _)); createdSinceSweep = 0; }
            live.Add(new(translation));
        }
        return translation.Text;
    }
    internal static string Get(string id) => Value(() => catalog.Get(id, Language), () => catalog.Get(id, SupportedLanguages.All[0]));
    internal static string InvariantText(string value) => values.TryGetValue(value, out var t) ? t.Invariant : value;
    private static object? Resolve(object? value) => value is string s && values.TryGetValue(s, out var t) ? t.Text : value;
    private static object? Invariant(object? value) => value is string s ? InvariantText(s) : value;
    internal static string Format(string id, params object?[] args) => Value(
        () => string.Format(Language.Culture, catalog.Get(id, Language), args.Select(Resolve).ToArray()),
        () => string.Format(CultureInfo.InvariantCulture, catalog.Get(id, SupportedLanguages.All[0]), args.Select(Invariant).ToArray()));
    internal static string Concat(params object?[] parts) => Value(() => string.Concat(parts.Select(Resolve)), () => string.Concat(parts.Select(Invariant)));
    internal static void ChangeLanguage(string culture)
    {
        Application.Current.Dispatcher.VerifyAccess();
        Language = SupportedLanguages.Resolve(culture);
        // Keep numeric editing/protocol culture stable. Only localized formatting uses the UI culture.
        CultureInfo.CurrentUICulture = Language.Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Language.Culture;
        WeakReference<Translation>[] snapshot;
        lock (gate) { live.RemoveAll(w => !w.TryGetTarget(out _)); snapshot = live.ToArray(); }
        foreach (var weak in snapshot) if (weak.TryGetTarget(out var text)) text.Refresh();
    }

    internal static string Mode(string value) => value switch
    {
        "Source" => L.Get("EmiGRp"),
        "Nodes" => L.Get("AqG0Ty"),
        "Output" => L.Get("DFQpI8"),
        "Art" => L.Get("ArtEdt"),
        _ => value
    };
    internal static string Status(string value) => value switch
    {
        "Ready" => L.Get("C5MSyI"),
        "Shared" => L.Get("EkKt0x"),
        "No mask" => L.Get("DL1yK4"),
        "Mask ready" => L.Get("DO9yft"),
        "Artifact" => L.Get("BTsuCC"),
        _ => value
    };
    internal static string Kind(string value) => value switch
    {
        "pixel" => L.Get("A9jAz0"),
        "group" => L.Get("BircZr"),
        _ => value
    };
    internal static object? Read(DependencyObject target, string property) => target.GetValue(properties[(target.GetType(), property)]!);
    internal static void Set(DependencyObject target, string property, object? value)
    {
        var key = (target.GetType(), property);
        if (!properties.TryGetValue(key, out var dp))
        {
            dp = property == "AutomationName" ? System.Windows.Automation.AutomationProperties.NameProperty
                : property == "AutomationHelp" ? System.Windows.Automation.AutomationProperties.HelpTextProperty
                : key.Item1.GetField(property + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.GetValue(null) as DependencyProperty;
            properties[key] = dp;
        }
        if (dp == null) throw new ArgumentException($"No dependency property {key.Item1.Name}.{property}");
        // Even translated defaults become user-owned once placed in an editor.
        // A later language change must never overwrite typing or reset its undo stack.
        if (target is System.Windows.Controls.TextBox { IsReadOnly: false } && property == "Text" && value is string input)
        { target.SetValue(dp, new string(input.ToCharArray())); return; }
        if (value is string text && values.TryGetValue(text, out var translation))
            BindingOperations.SetBinding(target, dp, new Binding(nameof(Translation.Text)) { Source = translation, Mode = BindingMode.OneWay });
        else target.SetValue(dp, value);
    }
    internal static T With<T>(T target, string property, object? value) where T : DependencyObject
    { Set(target, property, value); return target; }
    internal static void SetFactory(FrameworkElementFactory target, DependencyProperty property, string value)
    {
        if (values.TryGetValue(value, out var translation))
            target.SetBinding(property, new Binding(nameof(Translation.Text)) { Source = translation, Mode = BindingMode.OneWay });
        else target.SetValue(property, value);
    }
    internal static Binding Binding(string id)
    {
        var value = Get(id);
        values.TryGetValue(value, out var translation);
        return new Binding(nameof(Translation.Text)) { Source = translation, Mode = BindingMode.OneWay };
    }
}
