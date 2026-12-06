using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Data;
using Cuttr.App.Controls;

namespace Cuttr.App;

// A compact set of editable roles. Derived surfaces never introduce another independent color.
internal static class Appearance
{
    internal const string LatentLayerBrush = "LatentLayerBrush";
    internal const string LightLatentLayerColor = "#244D83";
    internal static readonly string[] Keys = ["WindowBrush", "PanelBrush", "ControlBrush", "HoverBrush", "TextBrush", "MutedBrush", "BorderBrush", "AccentBrush", "PromptBrush", "WarningBrush", "CutEdgeBrush", LatentLayerBrush];
    internal static readonly string[] Dark = ["#151515", "#202020", "#333333", "#464646", "#F2F2F2", "#B6B6B6", "#565656", "#D4D4D4", "#BDBDBD", "#EEEEEE", "#939393", "#91BDFF"];
    internal static readonly string[] Light = ["#F5F5F5", "#FAFAFA", "#E0E0E0", "#D4D4D4", "#161616", "#515151", "#999999", "#626262", "#484848", "#323232", "#727272", LightLatentLayerColor];
    private static readonly Dictionary<string, SolidColorBrush> brushes = [];
    private static readonly Dictionary<string, PaletteColor> sources = [];
    private sealed class PaletteColor : DependencyObject
    {
        public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Color), typeof(PaletteColor));
        public Color Color { get => (Color)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
    }
    internal static event Action? Changed;
    internal static Color Parse(string value) => Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$")
        ? (Color)ColorConverter.ConvertFromString(value) : throw new FormatException(L.Get("AFGEef"));

    internal static string NormalizeColor(string key, string value)
    {
        var color = Parse(value);
        if (key == LatentLayerBrush) return value.ToUpperInvariant();
        var gray = (byte)Math.Round(.2126 * color.R + .7152 * color.G + .0722 * color.B);
        return $"#{gray:X2}{gray:X2}{gray:X2}";
    }

    internal static void Initialize()
    {
        foreach (var key in Keys.Concat(["CheckerA", "CheckerB", "EmptyPromptBrush", "HighlightFill", "HighlightInk",
                     "PanelIconInk", "ControlIconInk", "CheckInk", "HoverCheckInk"]))
        {
            var source = sources[key] = new PaletteColor();
            var brush = brushes[key] = new SolidColorBrush();
            // ResourceDictionary seals unbound brushes. An expression keeps this shared
            // instance live for both code-created controls and retained canvas drawings.
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding(nameof(PaletteColor.Color)) { Source = source });
            Application.Current.Resources[key] = brush;
        }
        Apply(Preferences.Current.Colors);
    }

    internal static void Apply(IReadOnlyDictionary<string, string> colors)
    {
        Application.Current.Dispatcher.VerifyAccess();
        var parsed = Keys.Select(k => Parse(colors[k])).ToArray(); // Validate before changing anything.
        for (var i = 0; i < Keys.Length; i++) sources[Keys[i]].Color = parsed[i];
        sources["CheckerA"].Color = parsed[1];
        sources["CheckerB"].Color = parsed[2];
        var panel = sources["PanelBrush"].Color;
        var accent = sources["AccentBrush"].Color;
        var control = sources["ControlBrush"].Color;
        var text = sources["TextBrush"].Color;
        sources["PanelIconInk"].Color = SurfaceColors.LegibleInk(panel, text);
        sources["ControlIconInk"].Color = SurfaceColors.LegibleInk(control, text);
        sources["CheckInk"].Color = SurfaceColors.LegibleInk(control, accent);
        sources["HoverCheckInk"].Color = SurfaceColors.LegibleInk(sources["HoverBrush"].Color, accent);
        byte shade = panel.R > 160 ? (byte)Math.Round(panel.R * .7 + accent.R * .3) : accent.R;
        var highlight = Color.FromRgb(shade, shade, shade);
        var ink = shade >= 128 ? Colors.Black : Colors.White;
        sources["HighlightFill"].Color = highlight;
        sources["HighlightInk"].Color = ink;
        Application.Current.Resources["HighlightFillColor"] = highlight;
        Application.Current.Resources["HighlightInkColor"] = ink;
        var prompt = parsed[Array.IndexOf(Keys, "PromptBrush")];
        sources["EmptyPromptBrush"].Color = Color.FromArgb(prompt.A,
            (byte)Math.Round(prompt.R * .65), (byte)Math.Round(prompt.G * .65), (byte)Math.Round(prompt.B * .65));
        Changed?.Invoke();
    }

    internal static Dictionary<string, string> Preset(bool light) => Keys.Zip(light ? Light : Dark).ToDictionary(p => p.First, p => p.Second);
}

internal sealed class PreferenceData
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "en-US";
    public Dictionary<string, string> Colors { get; set; } = Appearance.Preset(false);
    public int RegionOutline { get; set; } = 6;
    public double MinimumLoopArea { get; set; } = 16;
    public double IslandAreaPercent { get; set; } = 5;
    public string ReconstructionColor { get; set; } = "#FF00FF";
    public int ReconstructionOutline { get; set; } = 2;
    public int ReconstructionFeather { get; set; } = 2;
    public bool ShowEffectMiniValues { get; set; } = true;
    public bool SeparateReconstructions { get; set; }
}

internal static class Preferences
{
    internal const int RegionOutlineMax = 64;
    internal static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cuttr", "preferences.json");
    internal static PreferenceData Current { get; private set; } = new();
    internal static string? LoadWarning { get; private set; }
    internal static PreferenceData Read(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1 ||
            !json.RootElement.TryGetProperty("Colors", out var palette) || palette.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(L.Get("Cw2Akb"));
        var value = json.RootElement.Deserialize<PreferenceData>() ?? throw new InvalidDataException(L.Get("AuW804"));
        if (value.Colors == null || !Appearance.Keys.Any(value.Colors.ContainsKey)) throw new InvalidDataException(L.Get("ARGb13"));
        var colors = Appearance.Preset(false);
        foreach (var key in Appearance.Keys)
            if (value.Colors.TryGetValue(key, out var color)) colors[key] = Appearance.NormalizeColor(key, color);
        if (!value.Colors.ContainsKey(Appearance.LatentLayerBrush) && Appearance.Parse(colors["PanelBrush"]).R >= 128)
            colors[Appearance.LatentLayerBrush] = Appearance.LightLatentLayerColor;
        value.Colors = colors;
        value.Language = SupportedLanguages.Resolve(value.Language).CultureName;
        value.RegionOutline = Math.Clamp(value.RegionOutline, 0, RegionOutlineMax);
        value.MinimumLoopArea = Math.Clamp(value.MinimumLoopArea, 0, 1000000);
        value.IslandAreaPercent = Math.Clamp(value.IslandAreaPercent, 0, 100);
        if (!System.Text.RegularExpressions.Regex.IsMatch(value.ReconstructionColor ?? "", "^#[0-9A-Fa-f]{6}$"))
            value.ReconstructionColor="#FF00FF";
        value.ReconstructionOutline=Math.Clamp(value.ReconstructionOutline,0,64);
        value.ReconstructionFeather=Math.Clamp(value.ReconstructionFeather,0,64);
        return value;
    }
    internal static void Load()
    {
        if (App.IsTestRun || !File.Exists(SettingsPath)) return;
        try { Current = Read(SettingsPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        { LoadWarning = error.Message; App.LogException(error, "Loading preferences; defaults used"); }
    }
    internal static void Save(string? path = null)
    {
        if (App.IsTestRun && path == null) return;
        path ??= SettingsPath;
        WriteAtomic(path, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
    }
    internal static void WriteAtomic(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

