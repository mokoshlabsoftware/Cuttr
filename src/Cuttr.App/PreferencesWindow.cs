using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using System.IO;
using System.Text.Json;

namespace Cuttr.App;

internal sealed class PreferencesWindow : Window
{
    private readonly Dictionary<string, TextBox> fields = [];
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
    private readonly Button save;
    private readonly Dictionary<string, string> openingColors = new(Preferences.Current.Colors);
    private readonly string openingLanguage = Preferences.Current.Language;
    private readonly int openingRegionOutline = Preferences.Current.RegionOutline;
    private readonly double openingIslandPercent = Preferences.Current.IslandAreaPercent;
    private TextBox? regionOutlineField;
    private readonly TextBox islandPercentField;
    private readonly TextBox loopAreaField = new();
    private readonly TextBox fillColor=new(), fillOutline=new(), fillFeather=new();
    private readonly CheckBox separatePatches=new(), effectMiniValues=new();
    private bool updating, discardChanges;
    internal PreferencesWindow()
    {
        LicenseWindowParts.ApplyTheme(this);
        L.Set(this, "Title", L.Get("APyvpi")); Width = 650; Height = 760; MinWidth = 570; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new(22) }; L.Set(this, "Content", root);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        save = Action(L.Get("EZDKee"), Close);
        actions.Children.Add(Action(L.Get("DooRIY"), () =>
        {
            discardChanges = true;
            Preferences.Current.Colors = openingColors;
            Preferences.Current.Language = openingLanguage;
            Preferences.Current.RegionOutline = openingRegionOutline;
            Preferences.Current.IslandAreaPercent = openingIslandPercent;
            Appearance.Apply(openingColors); L.ChangeLanguage(openingLanguage); Close();
        }));
        actions.Children.Add(save); DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        DockPanel.SetDock(message, Dock.Bottom); root.Children.Add(message);
        var tabs = new TabControl { BorderThickness = new(0) }; root.Children.Add(tabs);
        var general = new StackPanel { Margin = new(12) };
        var generalTab = L.With(L.With(new TabItem { }, "Header", L.Get("B2KFxx")), "Content", general); tabs.Items.Add(generalTab);
        effectMiniValues.IsChecked=Preferences.Current.ShowEffectMiniValues;
        effectMiniValues.Content="Display mini values in effect rows";
        general.Children.Add(effectMiniValues);
        general.Children.Add(Label(L.Get("B4B76h")));
        var language = new ComboBox { ItemsSource = SupportedLanguages.All, DisplayMemberPath = "NativeName", SelectedItem = L.Language, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 16) };
        general.Children.Add(language);
        general.Children.Add(Label(L.Get("Dhqkwe")));
        general.Children.Add(Label(L.Get("Aq33sA")));
        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedItem is SupportedLanguage selected)
            { Preferences.Current.Language = selected.CultureName; L.ChangeLanguage(selected.CultureName); }
        };
        var colors = new StackPanel { Margin = new(12) };
        tabs.Items.Add(L.With(L.With(new TabItem { }, "Header", L.Get("ALlWCX")), "Content", L.With(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "Content", colors)));

        var presets = new WrapPanel { Margin = new(0, 12, 0, 12) };
        presets.Children.Add(Action(L.Get("AfbbGW"), () => Apply(Appearance.Preset(false))));
        presets.Children.Add(Action(L.Get("DxgHkh"), () => Apply(Appearance.Preset(true))));
        presets.Children.Add(Action(L.Get("DkMJq3"), LoadColors));
        presets.Children.Add(Action(L.Get("ABZDJG"), SaveColors)); colors.Children.Add(presets);
        string[] labels = [L.Get("BEHptv"), L.Get("EQHRul"), L.Get("AzWgS5"), L.Get("D60H0a"), L.Get("BvmT82"), L.Get("C1YQKq"), L.Get("DIijIk"), L.Get("B6UALA"), L.Get("AAmDeW"), L.Get("EYJ6Yg"), L.Get("BBXVL6"), L.Get("LtClr0")];
        for (var i = 0; i < Appearance.Keys.Length; i++)
        {
            var key = Appearance.Keys[i];
            var row = new Grid { Margin = new(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new(46) }); row.ColumnDefinitions.Add(new() { Width = new(108) });
            var label = Label(labels[i]); label.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(label);
            var swatch = new Border { Height = 28, Width = 28, Margin = new(0, 3, 10, 3) };
            swatch.SetResourceReference(Border.BackgroundProperty, key); Grid.SetColumn(swatch, 1); row.Children.Add(swatch);
            var field = L.With(L.With(new TextBox { MaxLength = 7, Height = 34, VerticalContentAlignment = VerticalAlignment.Center}, "Text", Preferences.Current.Colors[key]),
                "ToolTip", L.Get(key == Appearance.LatentLayerBrush ? "AFGEef" : "CqH4v2"));
            L.Set(field,"AutomationName",labels[i]);
            fields[key] = field; Grid.SetColumn(field, 2); row.Children.Add(field); colors.Children.Add(row);
            field.TextChanged += (_, _) => ValidateAndApply();
        }
        var regions = new StackPanel { Margin = new(12) };
        tabs.Items.Add(L.With(L.With(new TabItem { }, "Header", L.Get("EVoyhD")), "Content", regions));
        regions.Children.Add(Label(L.Get("DF28M4")));
        regionOutlineField = L.With(L.With(new TextBox { MaxLength = 2, Height = 34, Width = 80, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new(0, 8, 0, 8) }, "Text", Preferences.Current.RegionOutline.ToString()), "ToolTip", L.Get("Cn6kHZ"));
        L.Set(regionOutlineField, "AutomationName", L.Get("DF28M4"));
        regions.Children.Add(regionOutlineField);
        regions.Children.Add(Label(L.Get("B0ypf0")));
        regionOutlineField.TextChanged += (_, _) => ValidateAndApply();
        regions.Children.Add(Label(L.Get("CrvPct")));
        islandPercentField = new TextBox { Width = 80, Height = 34, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new(0, 8, 0, 8),
            Text = openingIslandPercent.ToString(System.Globalization.CultureInfo.CurrentCulture) };
        L.Set(islandPercentField, "AutomationName", L.Get("CrvPct"));
        regions.Children.Add(islandPercentField);
        islandPercentField.TextChanged += (_, _) => ValidateAndApply();
        regions.Children.Add(Label(L.Get("LpArea")));
        loopAreaField.Width = 80;
        loopAreaField.HorizontalAlignment = HorizontalAlignment.Left;
        loopAreaField.Text = Preferences.Current.MinimumLoopArea.ToString(System.Globalization.CultureInfo.CurrentCulture);
        L.Set(loopAreaField,"AutomationName",L.Get("LpArea"));
        regions.Children.Add(loopAreaField);
        loopAreaField.TextChanged += (_,_) => ValidateAndApply();
        var reconstruction=new StackPanel {Margin=new(12)};
        tabs.Items.Add(L.With(new TabItem {Content=reconstruction},"Header",L.Get("RcFill")));
        foreach (var (key,field,value) in new[]{
            ("RcColr",fillColor,Preferences.Current.ReconstructionColor),
            ("RcOutl",fillOutline,Preferences.Current.ReconstructionOutline.ToString()),
            ("RcFthr",fillFeather,Preferences.Current.ReconstructionFeather.ToString())})
        {
            reconstruction.Children.Add(Label(L.Get(key)));
            field.Width=110; field.HorizontalAlignment=HorizontalAlignment.Left;
            field.Text=value; L.Set(field,"AutomationName",L.Get(key));
            reconstruction.Children.Add(field);
        }
        foreach (var field in new[]{fillColor,fillOutline,fillFeather})
            field.TextChanged+=(_,_)=>ValidateAndApply();
        separatePatches.IsChecked=Preferences.Current.SeparateReconstructions;
        // Workspace output composites each attachment into its PSD owner.
        tabs.SelectedIndex = 1;
        Closing += (_, e) => { if (!discardChanges && !Save()) e.Cancel = true; };
        if (Preferences.LoadWarning != null) L.Set(message, "Text", L.Get("DMSrLW"));
    }
    private static TextBlock Label(string text) => L.With(new global::System.Windows.Controls.TextBlock(){ TextWrapping = TextWrapping.Wrap }, "Text", text);
    private static Button Action(string text, Action action)
    { var button = L.With(new Button { }, "Content", text); button.Click += (_, _) => action(); return button; }
    private void Apply(Dictionary<string, string> colors)
    {
        updating = true;
        foreach (var (key, field) in fields) L.Set(field, "Text", colors[key]);
        updating = false; ValidateAndApply();
    }
    private bool ValidateAndApply()
    {
        if (updating) return true;
        bool valid = true;
        var colorError = "BStUd4";
        var colors = new Dictionary<string, string>();
        foreach (var (key, field) in fields)
        {
            try
            {
                var color = Appearance.NormalizeColor(key, field.Text);
                if (!color.Equals(field.Text, StringComparison.OrdinalIgnoreCase)) throw new FormatException();
                colors[key] = color;
                field.SetResourceReference(BorderBrushProperty, "BorderBrush");
            }
            catch (FormatException)
            {
                valid = false;
                if (key == Appearance.LatentLayerBrush) colorError = "AFGEef";
                field.SetResourceReference(BorderBrushProperty, "WarningBrush");
            }
        }
        int regionOutline = Preferences.Current.RegionOutline;
        bool outlineValid = true;
        if (regionOutlineField != null)
        {
            if (int.TryParse(regionOutlineField.Text, out var outline) && outline >= 0 && outline <= Preferences.RegionOutlineMax)
            { regionOutline = outline; regionOutlineField.SetResourceReference(BorderBrushProperty, "BorderBrush"); }
            else { valid = false; outlineValid = false; regionOutlineField.SetResourceReference(BorderBrushProperty, "WarningBrush"); }
        }
        bool percentValid = double.TryParse(islandPercentField.Text, System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.CurrentCulture, out var percent) && percent is >= 0 and <= 100;
        islandPercentField.SetResourceReference(BorderBrushProperty, percentValid ? "BorderBrush" : "WarningBrush");
        bool loopValid = double.TryParse(loopAreaField.Text, System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.CurrentCulture, out var loopArea) && loopArea is >= 0 and <= 1000000;
        loopAreaField.SetResourceReference(BorderBrushProperty, loopValid ? "BorderBrush" : "WarningBrush");
        valid &= percentValid && loopValid;
        bool patchValid=System.Text.RegularExpressions.Regex.IsMatch(fillColor.Text,"^#[0-9A-Fa-f]{6}$") &&
            int.TryParse(fillOutline.Text,out var outlinePx) && outlinePx is >=0 and <=64 &&
            int.TryParse(fillFeather.Text,out var featherPx) && featherPx is >=0 and <=64;
        valid &= patchValid;
        save.IsEnabled = valid;
        L.Set(message, "Text", valid ? L.Get("CEaNAi") : L.Get(!loopValid ? "LpErr0" : !patchValid ? "RcErr0" : !percentValid ? "CrvErr" : outlineValid ? colorError : "Cn6kHZ"));
        if (valid) { Preferences.Current.Colors = colors; Preferences.Current.RegionOutline = regionOutline;
            Preferences.Current.IslandAreaPercent = percent; Appearance.Apply(colors); }
        return valid;
    }
    private bool Save()
    {
        if (!ValidateAndApply()) return false;
        try {
            Preferences.Current.MinimumLoopArea = double.Parse(loopAreaField.Text, System.Globalization.CultureInfo.CurrentCulture);
            Preferences.Current.ReconstructionColor=fillColor.Text.ToUpperInvariant();
            Preferences.Current.ReconstructionOutline=int.Parse(fillOutline.Text);
            Preferences.Current.ReconstructionFeather=int.Parse(fillFeather.Text);
            Preferences.Current.ShowEffectMiniValues=effectMiniValues.IsChecked==true;
            Preferences.Current.SeparateReconstructions=separatePatches.IsChecked==true;
            Preferences.Save(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { L.Set(message, "Text", L.Concat(L.Get("A5qmAp"),error.Message)); return false; }
    }
    private void LoadColors()
    {
        var dialog = new OpenFileDialog { Title = L.Get("CHWWWE"), Filter = L.Get("EDcNnt") };
        if (dialog.ShowDialog(this) != true) return;
        try { Apply(Preferences.Read(dialog.FileName).Colors); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        { L.Set(message, "Text", L.Concat(L.Get("CscyUU"),error.Message)); }
    }
    private void SaveColors()
    {
        if (!ValidateAndApply()) return;
        var dialog = new SaveFileDialog { Title = L.Get("D6P5gt"), Filter = L.Get("EDcNnt"), FileName = "Cuttr-colors.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { Preferences.WriteAtomic(dialog.FileName, JsonSerializer.Serialize(new { Version = 1, Colors = Preferences.Current.Colors }, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { L.Set(message, "Text", L.Concat(L.Get("Ah16ta"),error.Message)); }
    }
}




