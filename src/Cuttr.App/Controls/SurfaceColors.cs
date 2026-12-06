using System.Windows.Media;

namespace Cuttr.App.Controls;

internal static class SurfaceColors
{
    // Linear-light sRGB values for relative luminance.
    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(i =>
    {
        double value = i / 255d;
        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }).ToArray();

    private static double Luminance(Color color) =>
        .2126 * Linear[color.R] + .7152 * Linear[color.G] + .0722 * Linear[color.B];

    internal static Color LegibleInk(Color body, Color ink)
    {
        double fill = Luminance(body), mark = Luminance(ink);
        if ((Math.Max(fill, mark) + .05) >= 3 * (Math.Min(fill, mark) + .05)
            && (fill >= .179 || mark > fill)) return ink;
        // Choose the higher-contrast endpoint when the preferred ink disappears.
        return fill < .179 ? Colors.White : Colors.Black;
    }

    internal static Color Mix(Color start, Color end, double progress)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * progress);
        return Color.FromRgb(Channel(start.R, end.R), Channel(start.G, end.G), Channel(start.B, end.B));
    }
}
