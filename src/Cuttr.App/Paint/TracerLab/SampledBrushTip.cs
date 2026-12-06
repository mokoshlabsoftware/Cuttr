using System.Buffers.Binary;
using System.Security.Cryptography;

namespace TracerLab.Imaging.Brushes;

/// <summary>
/// An immutable grayscale coverage mask used as the primary component of a
/// parametric brush. Coverage is stored row-major from top-left, where zero is
/// transparent and 255 is fully covered.
/// </summary>
public sealed record SampledBrushTip
{
    public const int MaximumDimension = 4096;
    public const int MaximumPixels = 16 * 1024 * 1024;

    public required int Width { get; init; }

    public required int Height { get; init; }

    public required byte[] Coverage { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public VectorStamp? VectorSource { get; init; }

    public string SourceName { get; init; } = string.Empty;

    public string SourceId { get; init; } = string.Empty;

    public string ContentHash { get; init; } = string.Empty;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Width, MaximumDimension);
        ArgumentOutOfRangeException.ThrowIfLessThan(Height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Height, MaximumDimension);
        ArgumentNullException.ThrowIfNull(Coverage);
        VectorSource?.Validate();
        int expectedLength = checked(Width * Height);
        if (expectedLength > MaximumPixels || Coverage.Length != expectedLength)
        {
            throw new ArgumentException("Sampled brush coverage does not match its dimensions.", nameof(Coverage));
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(SourceName.Length, 512);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(SourceId.Length, 512);
        if (!string.IsNullOrEmpty(ContentHash)
            && !string.Equals(ContentHash, ComputeContentHash(Width, Height, Coverage), StringComparison.Ordinal))
        {
            throw new ArgumentException("Sampled brush content hash is invalid.", nameof(ContentHash));
        }
    }

    public SampledBrushTip WithComputedHash() => this with
    {
        ContentHash = ComputeContentHash(Width, Height, Coverage)
    };

    internal double SampleNormalizedCoverage(double x, double y)
    {
        if (x < 0 || x > 1 || y < 0 || y > 1)
        {
            return 0;
        }

        double sourceX = x * (Width - 1);
        double sourceY = y * (Height - 1);
        int x0 = (int)Math.Floor(sourceX);
        int y0 = (int)Math.Floor(sourceY);
        int x1 = Math.Min(Width - 1, x0 + 1);
        int y1 = Math.Min(Height - 1, y0 + 1);
        double amountX = sourceX - x0;
        double amountY = sourceY - y0;
        double top = Lerp(Coverage[(y0 * Width) + x0], Coverage[(y0 * Width) + x1], amountX);
        double bottom = Lerp(Coverage[(y1 * Width) + x0], Coverage[(y1 * Width) + x1], amountX);
        return Lerp(top, bottom, amountY) / 255d;
    }

    public static string ComputeContentHash(int width, int height, ReadOnlySpan<byte> coverage)
    {
        byte[] input = new byte[checked(8 + coverage.Length)];
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4, 4), height);
        coverage.CopyTo(input.AsSpan(8));
        return "sha256:" + Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }

    private static double Lerp(double first, double second, double amount) =>
        first + ((second - first) * amount);
}
