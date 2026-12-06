using TracerLab.Imaging.Smudge;

namespace TracerLab.Imaging.Brushes;

internal static partial class NaturalMediaBrushPresets
{
    private static ParametricBrushDefinition[] DrawingMedia() =>
    [
        WithMaskedSoftGrain(new()
        {
            Id = "charcoal-dust", Name = "Charcoal Dust", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = PowderTip("Charcoal Dust", 5093, 360, 0.62), EnableTexture = true,
            SizeMultiplier = 1.35, Spacing = 0.14, Scatter = 0.16, AngleVariationDegrees = 145,
            Seed = 5093, EndOpacity = 1, PressIn = 0.35, LiftOut = 0.15,
            Material = new() { PaperSurface = PaperSurface.ColdPress, TextureStretch = 3.4, PaperSubtract = 0.08, Hardness = 1, Grain = 0.7, Dryness = 0.61, GrainScale = 1.8,
                PaintLoad = 2.7, AlphaHigh = 0.71 }
        }, amount: 0.74, scale: 5.5),
        new()
        {
            Id = "proko-pencil", Name = "Proko Pencil", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Chisel, AspectRatio = 0.65, AngleDegrees = -32,
            FollowDirection = 0.12, SizeMultiplier = 0.71, EnableTexture = true, Seed = 251,
            Spacing = 0.055, EndSize = 0.54, EndOpacity = 0.72,
            Material = new() { TextureStretch = 5, PaperSubtract = 0.12, Hardness = 0.7, Grain = 0.84, Dryness = 0.53, GrainScale = 1.8,
                PaintLoad = 3.1, EdgeRoughness = 0.05 }
        },
        new()
        {
            Id = "blackwing-pencil", Name = "Blackwing Pencil", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Flat, AspectRatio = 0.8, SizeMultiplier = 0.36,
            Spacing = 0.085, EnableTexture = true, Seed = 157, PressIn = 0.28,
            EndSize = 0.72, EndOpacity = 0.90,
            Material = new() { TextureStretch = 4, PaperSubtract = 0.09, Hardness = 0.57, Grain = 0.59, Dryness = 0.44, GrainScale = 1.55,
                PaintLoad = 1.85, Texture = 0.17, AlphaVariation = 0.16 }
        },
        new()
        {
            Id = "mccaig-pencil", Name = "McCaig Pencil", RenderMode = BrushRenderMode.ParametricAlpha,
            SizeMultiplier = 0.31, Spacing = 0.06, EnableTexture = true, Seed = 4571,
            PressIn = 0.29, LiftOut = 0.14, EndSize = 0.82, EndOpacity = 0.45,
            ContainmentBrush = ParametricBrushDefinition.RectangleOpacity() with
            { EndSize = 0.82, EndOpacity = 0.45, PressIn = 0.29, LiftOut = 0.14 },
            Material = new() { PaperSurface = PaperSurface.FineDrawing, DirectionalOverlay = 0.14, SoftGrainOverlay = 0.68, SoftGrainScale = 3.8, TextureStretch = 2.6, PaperSubtract = 0.035, PressureGrain = 1, SpeedDryness = 0.61,
                Hardness = 0.81, Grain = 0.99, Dryness = 0.59, GrainScale = 1.65, PaintLoad = 4.1 }
        },
        WithMaskedSoftGrain(new()
        {
            Id = "coarse-vine-charcoal", Name = "Coarse Vine Charcoal", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = CharcoalTip(), EnableTexture = true, SizeMultiplier = 0.91, Spacing = 0.07,
            AngleVariationDegrees = 9, WidthVariation = 0.44, Seed = 1381, EndSize = 0.73, EndOpacity = 0.76,
            Material = new() { SpeedDryness = 0.3, TextureStretch = 4.3, PaperSubtract = 0.14, Hardness = 1, Grain = 0.63, Dryness = 0.50, GrainScale = 2.2,
                PaintLoad = 5.2, AlphaHigh = 0.79 }
        }, amount: 0.61, scale: 4.8),
        WithMaskedSoftGrain(new()
        {
            Id = "willow-charcoal", Name = "Willow Charcoal", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Flat, AspectRatio = 0.55, SizeMultiplier = 0.76,
            EnableTexture = true, Spacing = 0.065, Seed = 331, EndSize = 0.35, EndOpacity = 0.94,
            Material = new() { TextureStretch = 13, PaperSubtract = 0.11, Hardness = 0.43, Texture = 0.71, BristleScale = 0.21,
                Grain = 0.52, GrainScale = 2.2, Dryness = 0.50, PaintLoad = 3.1, LoadDecay = 0.23 }
        }, amount: 0.48, scale: 4.2),
        WithMaskedSoftGrain(new()
        {
            Id = "sargent-charcoal", Name = "Sargent Charcoal", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = DryInkFlatTip(), EnableTexture = true, SizeMultiplier = 1.3, Spacing = 0.055,
            Scatter = 0.055, AngleVariationDegrees = 9, Seed = 2333, EndSize = 0.79, EndOpacity = 0.87,
            Material = new() { TextureStretch = 10, PaperSubtract = 0.09, Hardness = 1, Grain = 0.91, GrainScale = 1.95, Dryness = 0.44,
                PaintLoad = 7.2, AlphaHigh = 0.65 }
        }, amount: 0.55, scale: 5.1),
        new()
        {
            Id = "peak-pastel", Name = "Peak Pastel", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = PeakPastelTip(), EnableTexture = true, SizeMultiplier = 1.16, Spacing = 0.09,
            Scatter = 0.035, AngleVariationDegrees = 6, Seed = 677, WidthVariation = 0.45,
            PressIn = 0.13, LiftOut = 0.12, EndSize = 0.38, EndOpacity = 0.88,
            Material = new()
            {
                PaperSurface = PaperSurface.ColdPress, PaperScale = 4.4, PaperSubtract = 0.73,
                Hardness = 1, Grain = 0.83, Dryness = 0.51, GrainScale = 1.7,
                PaintLoad = 5.9, AlphaHigh = 0.78, LoadDecay = 0.14
            }
        },
        WithMaskedSoftGrain(new()
        {
            Id = "dusty-sweep", Name = "Dusty Sweep", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = PowderTip("Dusty Sweep", 3137, 510, 0.88), AspectRatio = 0.63,
            EnableTexture = true, SizeMultiplier = 1.48, Spacing = 0.10, Scatter = 0.075,
            AngleVariationDegrees = 14, Seed = 3137, EndSize = 0.43, EndOpacity = 0.94,
            Material = new() { TextureStretch = 9, PaperSubtract = 0.07, Hardness = 1, Grain = 0.91, Dryness = 0.59,
                GrainScale = 1.5, PaintLoad = 5.8, AlphaHigh = 0.68 }
        }, amount: 0.86, scale: 6.2),
        new()
        {
            Id = "molten-pastel", Name = "Molten Pastel", RenderMode = BrushRenderMode.ParametricAlpha,
            SampledTip = MoltenPastelTip(), EnableTexture = true, Spacing = 0.055, Seed = 727,
            PressIn = 0.17, LiftOut = 0.36, EndSize = 0.47, EndOpacity = 1,
            Scatter = 0.035, AngleVariationDegrees = 8, WidthVariation = 0.41,
            Material = new()
            {
                Hardness = 1, PaintLoad = 6.8, LoadDecay = 0.53, Grain = 0.57, GrainScale = 1.8,
                Dryness = 0.48, AlphaLow = 0.085, AlphaHigh = 0.83, SpeedDryness = 0.36,
                PaperSurface = PaperSurface.FineDrawing, PaperSubtract = 0.15, PaperScale = 2.4
            }
        },
        new()
        {
            Id = "concept-marker", Name = "Concept Marker", RenderMode = BrushRenderMode.ParametricAlpha,
            Shape = ParametricBrushShape.Chisel, AspectRatio = 0.38, AngleDegrees = 28, FollowDirection = 0.12,
            EnableTexture = true, SizeMultiplier = 0.9, Spacing = 0.055, Seed = 439,
            PressIn = 0.11, LiftOut = 0.035, EndSize = 0.34, EndOpacity = 0.62,
            Material = new()
            {
                Hardness = 0.91, PressureGrain = 0.82, Grain = 0.65, GrainScale = 1.25,
                Dryness = 0.52, PaintLoad = 6.7, SpeedDryness = 0.12,
                PaperSurface = PaperSurface.FineDrawing, PaperSubtract = 0.07, PaperScale = 1.8
            }
        }
    ];

    private static SampledBrushTip PeakPastelTip()
    {
        var noise = new SeededPerlinNoise(677);
        return MakeTip("Chipped pastel stick", 144, 105, (x, y) =>
        {
            double fleck = noise.Sample(35 * x + 0.8, 39 * y - 0.6);
            double fracture = noise.Sample(7.7 * x + 2.4, 6.3 * y + 3.8);
            double face = Math.Max(Math.Abs(x + 0.18 * y) / 0.86, Math.Abs(y - 0.12 * x) / 0.79);
            double edge = 1 - face + 0.25 * fracture + 0.09 * fleck;
            double chip = Feather(-0.31, 0.12, fracture + 0.48 * fleck + 0.30 * (1 - face));
            return Feather(-0.025, 0.085, edge) * chip;
        });
    }

    private static SampledBrushTip MoltenPastelTip()
    {
        var noise = new SeededPerlinNoise(727);
        return MakeTip("Worn soft pastel", 144, 112, (x, y) =>
        {
            double grain = noise.Sample(30 * x + 0.7, 28 * y + 0.3);
            double rim = noise.Sample(6 * x + 2.8, 8 * y - 0.5);
            double radius = Math.Sqrt(x * x + Math.Pow(1.12 * y - 0.16 * x, 2));
            double core = 1 - Feather(0.51, 0.84, radius + 0.09 * rim);
            double crumbs = Feather(-0.15, 0.38, grain + 0.53 * rim)
                * (1 - Feather(0.80, 0.98, radius));
            return Math.Max(core, crumbs);
        });
    }

    private static ParametricBrushDefinition WithMaskedSoftGrain(ParametricBrushDefinition brush, double amount, double scale)
    {
        if (brush.EndSize == 0 && brush.EndOpacity == 0) brush = brush.WithPresetPressure();
        return brush with
        {
            Material = brush.Material with { SoftGrainOverlay = amount, SoftGrainScale = scale },
            ContainmentBrush = ParametricBrushDefinition.RectangleOpacity() with
            {
                PressIn = brush.PressIn, LiftOut = brush.LiftOut,
                EndSize = brush.EndSize, EndOpacity = brush.EndOpacity
            }
        };
    }

    private static SampledBrushTip PowderTip(string name, int seed, int particles, double core)
    {
        const int side = 128;
        Random random = new(seed);
        byte[] coverage = new byte[side * side];
        for (int i = 0; i < particles; i++)
        {
            double angle = random.NextDouble() * 2 * Math.PI;
            double radius = Math.Pow(random.NextDouble(), 0.72);
            double cx = (side - 1) * (0.5 + 0.48 * radius * Math.Cos(angle));
            double cy = (side - 1) * (0.5 + 0.48 * radius * Math.Sin(angle));
            double size = 0.7 + 2.2 * random.NextDouble() * (1 - 0.65 * radius);
            for (int y = Math.Max(0, (int)(cy - size)); y <= Math.Min(side - 1, cy + size); y++)
            for (int x = Math.Max(0, (int)(cx - size)); x <= Math.Min(side - 1, cx + size); x++)
            {
                double distance = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                byte alpha = (byte)(255 * (1 - Feather(size * 0.45, size, distance)));
                coverage[y * side + x] = Math.Max(coverage[y * side + x], alpha);
            }
        }
        // The powder clings densely under the stick and breaks into grains outside its footprint.
        var noise = new SeededPerlinNoise(seed);
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            double u = 2d * x / (side - 1) - 1, v = 2d * y / (side - 1) - 1;
            double belly = Math.Max(0, 1 - Math.Sqrt(u * u + v * v) / core);
            double tooth = Feather(-0.25, 0.54, noise.Sample(x * 0.49 + 0.3, y * 0.49));
            int index = y * side + x;
            coverage[index] = Math.Max(coverage[index], (byte)(255 * belly * tooth));
        }
        return new SampledBrushTip { Width = side, Height = side, Coverage = coverage, SourceName = name }
            .WithComputedHash();
    }
}
