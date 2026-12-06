namespace TracerLab.Imaging.Smudge;

/// <summary>
/// Deterministic seeded 2D gradient (Perlin) noise used for the brush-streak texture.
/// Pure function of position and seed, so it is stable across runs, resolutions, and
/// thread counts.
/// </summary>
internal sealed class SeededPerlinNoise
{
    private readonly byte[] _permutation = new byte[512];

    public SeededPerlinNoise(int seed)
    {
        uint state = (uint)seed ^ 0x1F2E3D4C;
        byte[] basis = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            basis[i] = (byte)i;
        }

        for (int i = 255; i > 0; i--)
        {
            int j = (int)(Next(ref state) * (i + 1));
            (basis[i], basis[j]) = (basis[j], basis[i]);
        }

        for (int i = 0; i < 512; i++)
        {
            _permutation[i] = basis[i & 255];
        }
    }

    public double Sample(double x, double y)
    {
        int cellX = (int)Math.Floor(x) & 255;
        int cellY = (int)Math.Floor(y) & 255;
        x -= Math.Floor(x);
        y -= Math.Floor(y);
        double u = Fade(x);
        double v = Fade(y);
        int a = _permutation[cellX] + cellY;
        int b = _permutation[cellX + 1] + cellY;
        return ((Gradient(_permutation[a], x, y) * (1 - u)) + (Gradient(_permutation[b], x - 1, y) * u)) * (1 - v)
            + (((Gradient(_permutation[a + 1], x, y - 1) * (1 - u)) + (Gradient(_permutation[b + 1], x - 1, y - 1) * u)) * v);
    }

    private static double Next(ref uint state)
    {
        unchecked
        {
            state += 0x6D2B79F5;
            uint t = state;
            t = (t ^ (t >> 15)) * (t | 1);
            t ^= t + ((t ^ (t >> 7)) * (t | 61));
            return (t ^ (t >> 14)) / 4294967296.0;
        }
    }

    private static double Fade(double t) => t * t * t * ((t * ((t * 6) - 15)) + 10);

    private static double Gradient(int hash, double x, double y) =>
        (hash & 7) switch
        {
            0 => x + y,
            1 => -x + y,
            2 => x - y,
            3 => -x - y,
            4 => x,
            5 => -x,
            6 => y,
            _ => -y
        };
}
