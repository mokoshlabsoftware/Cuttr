using TracerLab.Imaging.Smudge;

namespace TracerLab.Imaging.Brushes;

public enum PaperSurface { Classic, FineDrawing, ColdPress, Laid, Woven, Sanded }

internal static class PaperTexture
{
    // Inputs are document coordinates divided by the chosen paper scale.
    internal static double Sample(PaperSurface surface, SeededPerlinNoise noise, double x, double y)
    {
        double fleck = noise.Sample(1.9 * x + 0.71, 1.9 * y - 0.23);
        switch (surface)
        {
            case PaperSurface.FineDrawing:
                double fiber = noise.Sample(0.85 * x + 1.7, 2.7 * y + 0.46);
                return 0.69 * Ramp(0.04, 0.61, 0.65 * fleck + 0.45 * fiber);
            case PaperSurface.ColdPress:
                double drift = noise.Sample(x * 0.31 + 1.7, y * 0.31 - 2.3);
                double hollow = noise.Sample(x * 0.67 + drift * 0.8, y * 0.70 + 0.32);
                return Ramp(-0.17, 0.40, hollow + 0.29 * drift + 0.19 * fleck);
            case PaperSurface.Laid:
                double rib = Math.Cos(Math.Tau * (y / 2.15 + 0.065 * noise.Sample(x * 0.31, y * 0.22)));
                double chain = Math.Cos(Math.Tau * (x / 21 + 0.03 * noise.Sample(x * 0.22, y * 0.24)));
                return Math.Clamp(0.75 * Ramp(0.21, 0.94, rib) + 0.19 * Ramp(0.95, 1, chain) + 0.16 * (0.5 + fleck), 0, 1);
            case PaperSurface.Woven:
                double u = x / 2.5 + 0.04 * noise.Sample(x * 0.4, y * 0.24);
                double v = y / 3.0 + 0.04 * noise.Sample(x * 0.24, y * 0.4);
                double warp = Math.Cos(Math.Tau * u), weft = Math.Cos(Math.Tau * v);
                double over = 0.5 + 0.5 * Math.Cos(Math.PI * u) * Math.Cos(Math.PI * v);
                return Ramp(-0.22, 0.82, warp * over + weft * (1 - over) + 0.16 * fleck);
            case PaperSurface.Sanded:
                double grit = noise.Sample(x * 3.15 + 0.72, y * 3.15 - 0.59);
                return Ramp(-0.23, 0.21, 0.78 * grit + 0.30 * fleck);
            default: throw new ArgumentOutOfRangeException(nameof(surface));
        }
    }

    private static double Ramp(double low, double high, double value)
    {
        double t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
