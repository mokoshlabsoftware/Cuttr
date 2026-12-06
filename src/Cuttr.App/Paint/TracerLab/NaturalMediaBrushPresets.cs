using TracerLab.Imaging.Smudge;

namespace TracerLab.Imaging.Brushes;

internal static partial class NaturalMediaBrushPresets
{
    private static readonly ParametricBrushDefinition[] Presets =
    [
        new()
        {
            Id = "natural-watercolor",
            Name = "Watercolor Bloom",
            RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = WatercolorTip(),
            EnableTexture = true,
            SizeMultiplier = 1.35,
            Flow = 0.78,
            Spacing = 0.075,
            Scatter = 0.095,
            WidthVariation = 0.55,
            AngleVariationDegrees = 34,
            Seed = 231,
            Material = new AlphaBrushMaterial
            {
                Hardness = 1, Grain = 0.35, GrainScale = 5, PaintLoad = 0.95,
                LoadDecay = 0.3, AlphaVariation = 0.48, AlphaHigh = 0.8, AlphaGamma = 0.72
            }
        },
        WithMaskedSoftGrain(new()
        {
            Id = "natural-charcoal",
            Name = "Broken Charcoal",
            RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = CharcoalTip(),
            EnableTexture = true,
            Flow = 0.92,
            Spacing = 0.15,
            Scatter = 0.18,
            WidthVariation = 0.52,
            AngleVariationDegrees = 28,
            Seed = 509,
            Material = new AlphaBrushMaterial
            {
                Hardness = 1, Grain = 0.8, GrainScale = 2.6, Dryness = 0.56,
                LoadDecay = 0.2, AlphaVariation = 0.3, AlphaHigh = 0.64, AlphaGamma = 0.8
            }
        }, amount: 0.69, scale: 5),
        new()
        {
            Id = "natural-sponge",
            Name = "Sponge Stipple",
            RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = ParticleTip("Sponge Stipple", 419, 82, ink: false),
            EnableTexture = true,
            SizeMultiplier = 1.15,
            Flow = 0.96,
            Spacing = 0.36,
            Scatter = 0.18,
            WidthVariation = 0.32,
            AngleVariationDegrees = 155,
            Seed = 419,
            Material = new AlphaBrushMaterial
            {
                Hardness = 1, Grain = 0.17, LoadDecay = 0.22,
                AlphaVariation = 0.42, AlphaHigh = 0.77, AlphaGamma = 0.88
            }
        },
        new()
        {
            Id = "natural-splatter",
            Name = "Ink Spatter",
            RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = ParticleTip("Ink Spatter", 733, 29, ink: true),
            AlternateTips = [ParticleTip("Pin spray", 142, 96, true), ParticleTip("Split drop", 328, 16, true),
                ParticleTip("Dragged splash", 457, 34, true), ParticleTip("Blot", 624, 12, true)],
            EnableTexture = true,
            SizeMultiplier = 1.55,
            Flow = 0.96,
            Spacing = 0.38,
            Scatter = 0.18,
            WidthVariation = 0.75,
            AngleVariationDegrees = 170,
            Seed = 733,
            Material = new AlphaBrushMaterial
            {
                Hardness = 1, LoadDecay = 0.14, AlphaVariation = 0.53, AlphaHigh = 0.7
            }
        },
        new()
        {
            Id = "natural-bristle",
            Name = "Weathered Bristle",
            RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Rake,
            EnableTexture = true,
            AspectRatio = 0.63,
            RakeCount = 10,
            Flow = 0.86,
            Spacing = 0.05,
            Scatter = 0.025,
            WidthVariation = 0.78,
            AngleVariationDegrees = 4.5,
            Seed = 907,
            Material = new AlphaBrushMaterial
            {
                Hardness = 0.83, Texture = 0.53, Grain = 0.48, Dryness = 0.54,
                BristleScale = 0.12, EdgeRoughness = 0.18, PaintLoad = 0.94,
                LoadDecay = 0.53, AlphaVariation = 0.92, AlphaLow = 0.055, AlphaHigh = 0.72
            }
        },
        new() { Id = "sponge-nib", Name = "Flat Stipple Nib", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = ParticleTip("Coarse sponge", 278, 90, false), RectangularEnvelope = true,
            AspectRatio = 0.4, Spacing = 0.12, Scatter = 0.32, AngleVariationDegrees = 120, Flow = 1,
            Material = new() { Hardness = 1, AlphaHigh = 0.55 } },
        new() { Id = "mixer-filbert", Name = "Wet Filbert", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Flat, AspectRatio = 0.68, Spacing = 0.08, MixerPickup = 0.97, MixerCarry = 0.85,
            Material = new() { Hardness = 0.58 } },
        new() { Id = "mixer-knife", Name = "Loaded Palette Knife", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Chisel, AspectRatio = 0.33, FollowDirection = 0, AngleDegrees = -32,
            Spacing = 0.06, MixerPickup = 0.83, MixerCarry = 3.0 },
        new() { Id = "mixer-mop", Name = "Soft Mop Blender", RenderMode = BrushRenderMode.ParametricAlpha,
            Spacing = 0.08, SizeMultiplier = 1.35, MixerPickup = 1, MixerCarry = 0.34,
            Material = new() { Hardness = 0.18 } },
        new() { Id = "dry-scumble", Name = "Dry Scumble", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = CharcoalTip(), EnableTexture = true, Scatter = 0.1, AngleVariationDegrees = 53,
            Spacing = 0.19, Seed = 389, Material = new() { Grain = 0.96, Dryness = 0.65, GrainScale = 4.8,
                AlphaHigh = 0.57, LoadDecay = 0.48, Hardness = 1 } },
        new() { Id = "dry-fan", Name = "Split Fan", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Rake, RakeCount = 5, AspectRatio = 0.49, EnableTexture = true,
            Spacing = 0.08, WidthVariation = 0.52, Seed = 119, Material = new() { Grain = 0.7, Dryness = 0.59,
                Texture = 0.45, AlphaVariation = 0.82, LoadDecay = 0.58, AlphaHigh = 0.72 } },
        new() { Id = "dry-pastel", Name = "Dusty Pastel", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Flat, AspectRatio = 0.52, EnableTexture = true, Spacing = 0.09,
            Scatter = 0.05, AngleVariationDegrees = 12, Seed = 457, Material = new() { Grain = 0.98, Dryness = 0.59,
                GrainScale = 2.1, Hardness = 0.63, AlphaHigh = 0.62, LoadDecay = 0.25 } },
        new()
        {
            Id = "dry-ink-flat", Name = "Dry Ink Flat", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = DryInkFlatTip(), EnableTexture = true, Spacing = 0.045, Seed = 617,
            PressIn = 0.12, LiftOut = 0.035,
            Material = new() { TextureStretch = 10, PaperSubtract = 0.08, Hardness = 1, PaintLoad = 5.5, Grain = 0.53, GrainScale = 2.1,
                Dryness = 0.56, Texture = 0.25, LoadDecay = 0.18 }
        },
        new()
        {
            Id = "dry-ink-sweep", Name = "Frayed Ink Sweep", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = FrayedInkTip(), EnableTexture = true, Spacing = 0.035, Seed = 821,
            WidthVariation = 0.7, AngleVariationDegrees = 2.4, Scatter = 0.014,
            PressIn = 0.013, LiftOut = 0.025, EndSize = 0.36, EndOpacity = 0.80,
            Material = new() { TextureStretch = 1.55, EdgeSpeckles = 0.97, Hardness = 1, PaintLoad = 8, Grain = 0.15, GrainScale = 2.5,
                Dryness = 0.43, AlphaLow = 0.12, AlphaHigh = 0.64, LoadDecay = 0.06 }
        },
        .. DrawingMedia()
    ];

    internal static IReadOnlyList<ParametricBrushDefinition> Create() => Presets.Select(preset =>
        preset.SampledTip is { } tip ? preset with { SampledTip = CloneTip(tip), AlternateTips = preset.AlternateTips?.Select(CloneTip).ToArray() } : preset)
        .ToArray();

    private static SampledBrushTip CloneTip(SampledBrushTip tip) => tip with { Coverage = (byte[])tip.Coverage.Clone() };

    private static SampledBrushTip WatercolorTip()
    {
        SeededPerlinNoise noise = new(231);
        return MakeTip("Watercolor Bloom", 128, 112, (x, y) =>
        {
            double angle = Math.Atan2(y, x);
            double irregularEdge = 0.79 + 0.085 * Math.Sin(3 * angle + 0.7)
                + 0.05 * Math.Cos(5 * angle) + 0.04 * Math.Sin(9 * angle);
            double distanceFromEdge = irregularEdge - Math.Sqrt(x * x + y * y);
            double pigment = 0.41 + 0.26 * noise.Sample(x * 2 + 2.7, y * 2 - 5.1)
                + 0.13 * noise.Sample(x * 5 - 3.3, y * 5 + 9.4);
            double pool = 0.24 * Math.Exp(-Math.Pow((distanceFromEdge - 0.075) / 0.068, 2));
            return Feather(-0.055, 0.077, distanceFromEdge) * (pigment + pool);
        });
    }

    private static SampledBrushTip DryInkFlatTip()
    {
        SeededPerlinNoise noise = new(617);
        return MakeTip("Split flat bristles", 192, 150, (x, y) =>
        {
            double fiber = x + 0.012 * Math.Sin(y * 2.5 + 3 * x);
            double bundle = noise.Sample(fiber * 5.4 + 0.3, 1.7);
            double hair = noise.Sample(fiber * 47 + 2.3, y * 0.26 + 3.8);
            double ink = Feather(-0.48, 0.10, bundle + 0.49 * hair + 0.09 * x);
            double edge = 0.91 - Math.Abs(fiber) + 0.055 * hair;
            double end = 0.76 + 0.12 * bundle + 0.09 * hair - Math.Abs(y);
            return ink * Feather(0, 0.03, edge) * Feather(0, 0.045, end);
        });
    }

    private static SampledBrushTip FrayedInkTip()
    {
        SeededPerlinNoise noise = new(821);
        return MakeTip("Frayed ink tuft", 192, 192, (x, y) =>
        {
            // A full belly feeds the mark. Tufts of unequal length rake out its two ends.
            double fiber = x + 0.045 * y * y - 0.025 * x * y;
            double tuft = noise.Sample(fiber * 5.8 + 0.37, 4.2);
            double hair = noise.Sample(fiber * 39 + 0.6, y * 0.17 + 1.2);
            double reach = 0.60 + 0.53 * tuft + 0.18 * hair;
            double end = reach - Math.Abs(y - 0.31 * fiber);
            double edge = 0.83 - Math.Abs(fiber) + 0.105 * tuft + 0.095 * hair;
            double fringe = Feather(-0.08, 0.20, edge + 0.55 * hair);
            double coverage = Feather(-0.015, 0.025, edge) * Feather(0, 0.028, end);
            return coverage * (0.97 - 0.97 * (1 - fringe) * (1 - Feather(0.04, 0.25, edge)));
        });
    }

    private static SampledBrushTip CharcoalTip()
    {
        SeededPerlinNoise noise = new(509);
        return MakeTip("Broken Charcoal", 128, 76, (x, y) =>
        {
            double mark = 0.72 - Math.Pow(Math.Abs(x), 3) - Math.Pow(Math.Abs(y), 3)
                + 0.32 * noise.Sample(x * 4.7 + 1.7, y * 3.2 + 6.2);
            double chunks = noise.Sample(x * 5 + 9.1, y * 4 + 2.5)
                + 0.33 * noise.Sample(x * 31 - 2.9, y * 22 - 4.6);
            return Feather(-0.025, 0.065, mark) * Feather(-0.34, 0.24, chunks);
        });
    }

    private static SampledBrushTip ParticleTip(string name, int seed, int count, bool ink)
    {
        Random random = new(seed);
        List<Particle> particles = [];
        for (int index = 0; index < count; index++)
        {
            double angle = random.NextDouble() * 2 * Math.PI;
            double distance = (ink ? 0.25 : 0.05) + Math.Sqrt(random.NextDouble()) * (ink ? 0.61 : 0.76);
            double radius = 0.018 + Math.Pow(random.NextDouble(), 2) * (ink ? 0.085 : 0.135);
            particles.Add(new(Math.Cos(angle) * distance, Math.Sin(angle) * distance, radius,
                0.45 + random.NextDouble() * 0.55));
        }
        return MakeTip(name, 128, 128, (x, y) =>
        {
            double amount = 0;
            if (ink)
            {
                double angle = Math.Atan2(y + 0.08, x - 0.07);
                double core = seed switch { 142 => 0.05, 328 => 0.22, 624 => 0.49, _ => 0.31 };
                double radius = core + 0.095 * Math.Sin(3 * angle) + 0.058 * Math.Cos(7 * angle + 0.3);
                double distance = Math.Sqrt(Math.Pow((x - 0.07) * (seed == 457 ? 2.5 : 1), 2) + Math.Pow(y + 0.08, 2));
                amount = Feather(-0.022, 0.022, radius - distance);
                if (seed == 328)
                    amount = Math.Max(amount, Feather(-0.02, 0.02, 0.18 - Math.Sqrt(Math.Pow(x + 0.39, 2) + Math.Pow(y - 0.22, 2))));
            }
            foreach (Particle particle in particles)
            {
                double dx = x - particle.X;
                double dy = 1.15 * (y - particle.Y);
                double radius = particle.Radius;
                double spot = 1 - Feather(0.54 * radius * radius, radius * radius, dx * dx + dy * dy);
                amount = Math.Max(amount, spot * particle.Strength);
            }
            return amount;
        });
    }

    private static SampledBrushTip MakeTip(string name, int width, int height, Func<double, double, double> sample)
    {
        byte[] coverage = new byte[width * height];
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            double x = 2 * column / (width - 1d) - 1;
            double y = 2 * row / (height - 1d) - 1;
            coverage[row * width + column] = (byte)Math.Round(255 * Math.Clamp(sample(x, y), 0, 1));
        }
        return new SampledBrushTip { Width = width, Height = height, Coverage = coverage, SourceName = name }
            .WithComputedHash();
    }

    private static double Feather(double low, double high, double value)
    {
        double t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private readonly record struct Particle(double X, double Y, double Radius, double Strength);
}
