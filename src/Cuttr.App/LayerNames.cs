using System.Text;

namespace Cuttr.App;

internal static class LayerNames
{
    public static string Ascii(string value)
    {
        if (value.All(c => c <= 127)) return value;
        var name = new string(value.Normalize(NormalizationForm.FormKD).Where(c => c <= 127).ToArray());
        return string.IsNullOrWhiteSpace(name) ? "Layer" : name;
    }
}
