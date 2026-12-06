namespace TracerLab.Imaging.Brushes;

public enum StrokeDabMode { Legacy, Uniform, BuildUp }

public readonly record struct StrokeWidthPoint(double Progress, double Width);

public readonly record struct StrokePenSample(double Progress, double Pressure, double? TiltX = null, double? TiltY = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    double? ElapsedMs = null, bool PointerOnly = false);

public sealed record FreeDrawingBrushDynamics
{
    public static FreeDrawingBrushDynamics Default { get; } = new();
    public double SpeedScale { get; init; } = 1;
    public double StartStrength { get; init; } = 1;
    public double MiddleStrength { get; init; } = 1;
    public double EndStrength { get; init; } = 1;
    public double MiddlePosition { get; init; } = 0.5;
    public double StrengthRandomness { get; init; }
    public int StrengthFrequency { get; init; } = 6;

    internal bool ModulatesStrength => StartStrength != 1 || MiddleStrength != 1 || EndStrength != 1 || StrengthRandomness > 0;

    internal double StrengthAt(double progress, int seed, int strokeId)
    {
        if (!ModulatesStrength) return 1;
        double strength = progress <= MiddlePosition
            ? Blend(StartStrength, MiddleStrength, progress / MiddlePosition)
            : Blend(MiddleStrength, EndStrength, (progress - MiddlePosition) / (1 - MiddlePosition));
        if (StrengthRandomness == 0) return strength;
        double position = Math.Clamp(progress, 0, 1) * StrengthFrequency;
        int left = (int)position;
        double loss = Blend(Noise(left), Noise(left + 1), position - left);
        return strength * (1 - StrengthRandomness * loss);

        double Noise(int cell) =>
            (1 + ParametricAlphaBrushRenderer.SignedHash(seed, strokeId, cell, 0x31B752ADu)) * 0.5;
        static double Blend(double a, double b, double t) => a + (b - a) * (t * t * (3 - 2 * t));
    }

    public double StartTaper { get; init; }
    public double EndTaper { get; init; }
    public StrokeWidthPoint[]? WidthPoints { get; init; }
    public double Opacity { get; init; } = 1;
    public StrokeDabMode DabMode { get; init; }
    public double PressureToWidth { get; init; }
    public double PressureToFlow { get; init; }
    public double TiltToAngle { get; init; }

    public void Validate()
    {
        if (new[] { StartStrength, MiddleStrength, EndStrength, StrengthRandomness, StartTaper, EndTaper, Opacity, PressureToWidth, PressureToFlow, TiltToAngle }
            .Any(value => !(value >= 0 && value <= 1)) || !Enum.IsDefined(DabMode)
            || !(MiddlePosition >= 0.01 && MiddlePosition <= 0.99) || StrengthFrequency is < 1 or > 64
            || !(SpeedScale >= 0.1 && SpeedScale <= 4))
            throw new ArgumentException("Invalid stroke dynamics.");

        double previous = 0;
        foreach (StrokeWidthPoint point in WidthPoints ?? [])
        {
            if (!(point.Progress > previous && point.Progress < 1) || !(point.Width >= 0 && point.Width <= 4))
                throw new ArgumentException("Width points must be ordered and use widths from 0 to 400%.");
            previous = point.Progress;
        }
    }

    public double WidthAt(double progress, bool isDot, double pressure)
    {
        StrokeWidthPoint left = new(0, 1), right = new(1, 1);
        foreach (StrokeWidthPoint point in WidthPoints ?? [])
        {
            if (point.Progress >= progress)
            {
                right = point;
                break;
            }
            left = point;
        }
        double width = left.Width + (right.Width - left.Width) * ((progress - left.Progress) / (right.Progress - left.Progress));
        if (!isDot)
            width *= Taper(progress, StartTaper) * Taper(1 - progress, EndTaper);
        return width * (1 - PressureToWidth * (1 - pressure));
    }

    private static double Taper(double progress, double length)
    {
        if (length <= 0 || progress >= length) return 1;
        double t = progress / length;
        return t * t * (3 - 2 * t);
    }
}

internal sealed class StrokePenInput(IReadOnlyList<StrokePenSample> samples)
{
    internal const double ReferenceSpeed = 240; // Document pixels per second.

    internal double SpeedAt(double progress, double pathLength)
    {
        if (samples.Count < 2 || samples[0].ElapsedMs is null || pathLength <= 0) return ReferenceSpeed;
        double window = Math.Min(0.5, 6 / pathLength);
        double left = Math.Max(samples[0].Progress, progress - window);
        double right = Math.Min(samples[^1].Progress, progress + window);
        double? duration = At(right).ElapsedMs - At(left).ElapsedMs;
        if (duration is not double ms || right <= left) return ReferenceSpeed;
        return Math.Clamp((right - left) * pathLength * 1000 / Math.Max(0.25, ms), 1, 5000);
    }

    internal StrokePenSample At(double progress)
    {
        if (samples.Count == 0) return new(progress, 1);
        if (progress <= samples[0].Progress) return samples[0];
        if (progress >= samples[^1].Progress) return samples[^1];
        int first = 0, last = samples.Count - 1;
        while (last - first > 1)
        {
            int middle = (first + last) / 2;
            if (samples[middle].Progress < progress) first = middle;
            else last = middle;
        }
        StrokePenSample a = samples[first], b = samples[last];
        double t = (progress - a.Progress) / (b.Progress - a.Progress);
        return new(progress, a.Pressure + (b.Pressure - a.Pressure) * t,
            Blend(a.TiltX, b.TiltX), Blend(a.TiltY, b.TiltY), Blend(a.ElapsedMs, b.ElapsedMs), a.PointerOnly);

        double? Blend(double? left, double? right) => left + (right - left) * t;
    }
}
