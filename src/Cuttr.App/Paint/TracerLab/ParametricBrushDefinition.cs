using System.Text.Json.Serialization;

namespace TracerLab.Imaging.Brushes;

public enum ParametricBrushShape
{
    Round,
    Flat,
    Chisel,
    Rake,
    Rectangle
}

public enum BrushStrengthResponse
{
    Width,
    Opacity,
    PerlinOpacity
}

public enum BrushRenderMode
{
    Vector,
    ParametricAlpha
}

/// <summary>
/// Controls contact, texture, and alpha response for a procedurally rasterized tip.
/// All values are resolution independent; generated pixels are only a display cache.
/// </summary>
public sealed record AlphaBrushMaterial
{
    public double Hardness { get; init; } = 0.9;

    public double Texture { get; init; }

    public double Grain { get; init; }

    public double Dryness { get; init; }

    public PaperSurface PaperSurface { get; init; }
    public double EdgeSpeckles { get; init; }
    public double DirectionalOverlay { get; init; }
    public double SoftGrainOverlay { get; init; }
    public double SoftGrainScale { get; init; } = 4;
    public double PressureGrain { get; init; }
    public double SpeedDryness { get; init; }
    public double TextureStretch { get; init; } = 1;
    public double PaperSubtract { get; init; }
    public double PaperScale { get; init; } = 3;

    public double GrainScale { get; init; } = 3.5;

    public double BristleScale { get; init; } = 0.16;

    public double EdgeRoughness { get; init; }

    public int NoiseOctaves { get; init; } = 3;

    public double PaintLoad { get; init; } = 1;

    public double LoadDecay { get; init; }

    public double AlphaVariation { get; init; }

    public double AlphaLow { get; init; }

    public double AlphaHigh { get; init; } = 1;

    public double AlphaGamma { get; init; } = 1;

    public void Validate()
    {
        ValidateRange(Hardness, 0, 1, nameof(Hardness));
        ValidateRange(Texture, 0, 1, nameof(Texture));
        ValidateRange(Grain, 0, 1, nameof(Grain));
        ValidateRange(Dryness, 0, 1, nameof(Dryness));
        if (!Enum.IsDefined(PaperSurface)) throw new ArgumentOutOfRangeException(nameof(PaperSurface));
        ValidateRange(EdgeSpeckles, 0, 1, nameof(EdgeSpeckles));
        ValidateRange(DirectionalOverlay, 0, 1, nameof(DirectionalOverlay));
        ValidateRange(SoftGrainOverlay, 0, 1, nameof(SoftGrainOverlay));
        ValidateRange(SoftGrainScale, 0.25, 32, nameof(SoftGrainScale));
        ValidateRange(PressureGrain, 0, 1, nameof(PressureGrain));
        ValidateRange(SpeedDryness, 0, 1, nameof(SpeedDryness));
        ValidateRange(TextureStretch, 1, 32, nameof(TextureStretch));
        ValidateRange(PaperSubtract, 0, 1, nameof(PaperSubtract));
        ValidateRange(PaperScale, 0.25, 32, nameof(PaperScale));
        ValidateRange(GrainScale, 0.1, 20, nameof(GrainScale));
        ValidateRange(BristleScale, 0.02, 1, nameof(BristleScale));
        ValidateRange(EdgeRoughness, 0, 0.35, nameof(EdgeRoughness));
        ArgumentOutOfRangeException.ThrowIfLessThan(NoiseOctaves, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(NoiseOctaves, 6);
        ValidateRange(PaintLoad, 0, 8, nameof(PaintLoad));
        ValidateRange(LoadDecay, 0, 1, nameof(LoadDecay));
        ValidateRange(AlphaVariation, 0, 1, nameof(AlphaVariation));
        ValidateRange(AlphaLow, 0, 1, nameof(AlphaLow));
        ValidateRange(AlphaHigh, 0, 1, nameof(AlphaHigh));
        if (AlphaHigh <= AlphaLow)
        {
            throw new ArgumentException("Alpha high must be greater than alpha low.");
        }

        ValidateRange(AlphaGamma, 0.25, 4, nameof(AlphaGamma));
    }

    private static void ValidateRange(double value, double minimum, double maximum, string parameterName)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName, value, $"Value must be finite and in the range {minimum}..{maximum}.");
        }
    }
}

/// <summary>
/// A compact, render-independent description of a procedural brush. Values use
/// document-space-relative units so a brush remains stable across preview and export.
/// </summary>
public sealed record ParametricBrushDefinition
{
    public string Id { get; init; } = "round-clean";

    public string Name { get; init; } = "Round Clean";

    public ParametricBrushShape Shape { get; init; } = ParametricBrushShape.Round;

    /// <summary>
    /// Optional imported alpha tip. When present it replaces the procedural
    /// shape for coverage while retaining all parametric dynamics and material
    /// controls.
    /// </summary>
    public SampledBrushTip? SampledTip { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SampledBrushTip[]? AlternateTips { get; init; }
    public double PressIn { get; init; } = 0.18;
    public double LiftOut { get; init; } = 0.23;
    public double EndSize { get; init; }
    public double EndOpacity { get; init; }

    internal double StrengthToSize => EndSize > 0 || EndOpacity > 0 ? EndSize : EffectiveWidthResponse;
    internal double StrengthToOpacity => EndSize > 0 || EndOpacity > 0 ? EndOpacity :
        Math.Max(EffectiveOpacityResponse, 1 - EffectiveWidthResponse);

    internal double StrokePressure(double progress)
    {
        static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        return (PressIn > 0 ? Ease(progress / PressIn) : 1) * (LiftOut > 0 ? Ease((1 - progress) / LiftOut) : 1);
    }

    public ParametricBrushDefinition WithPresetPressure() => this with
    {
        EndSize = RenderMode == BrushRenderMode.Vector || Shape == ParametricBrushShape.Chisel ? 0.94 :
            MixerPickup > 0 ? 0.65 : OpacityResponse > 0 ? 0 : 0.28,
        EndOpacity = RenderMode == BrushRenderMode.Vector ? 0 : 0.97
    };

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ParametricBrushDefinition? ContainmentBrush { get; init; }
    public double ContainmentScale { get; init; } = 1;

    public bool RectangularEnvelope { get; init; }
    public double MixerPickup { get; init; }
    public double MixerCarry { get; init; } = 1;

    /// <summary>
    /// Multiplies a sampled tip by the selected procedural shape. Zero keeps the
    /// sampled tip unchanged and one applies the full procedural mask.
    /// </summary>
    public double ProceduralMaskStrength { get; init; }

    // Vector is the deserialization default so version-1 libraries and old recipes
    // retain their exact rendering unless explicitly migrated by the user.
    public BrushRenderMode RenderMode { get; init; } = BrushRenderMode.Vector;

    public double SizeMultiplier { get; init; } = 1;

    public double WidthResponse { get; init; } = 1;

    public double WidthResponseGamma { get; init; } = 1;

    public double OpacityResponse { get; init; }

    public double OpacityResponseGamma { get; init; } = 1;

    public bool UsePerlinOpacity { get; init; }

    public bool EnableTexture { get; init; }

    // Read old brush libraries and recipe brush descriptors without writing the
    // retired mutually exclusive response field back out.
    [JsonPropertyName("strengthResponse")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BrushStrengthResponse? LegacyStrengthResponse { get; init; }

    // Cached diameters encode strength multiplied by SizeMultiplier. Opacity
    // brushes use SizeMultiplier only for their footprint, leaving the shared
    // stroke size control authoritative over final size.
    internal double GetFootprintDiameter(double encodedStrength, double sizeMultiplier = 1)
    {
        double fixedDiameter = SizeMultiplier;
        if (RenderMode == BrushRenderMode.Vector || WidthResponseGamma == 1)
        {
            return sizeMultiplier * Lerp(fixedDiameter, Math.Max(0, encodedStrength), EffectiveWidthResponse);
        }

        double normalizedStrength = Math.Max(0, encodedStrength / SizeMultiplier);
        double curvedStrength = normalizedStrength <= 1
            ? Math.Pow(normalizedStrength, WidthResponseGamma)
            : normalizedStrength;
        double strengthDiameter = SizeMultiplier * curvedStrength;
        return sizeMultiplier * Lerp(fixedDiameter, strengthDiameter, EffectiveWidthResponse);
    }

    internal double GetOpacityStrength(double encodedStrength)
    {
        double strength = Math.Clamp(encodedStrength / SizeMultiplier, 0, 1);
        strength = Math.Pow(strength, OpacityResponseGamma);
        return Lerp(1, strength, EffectiveOpacityResponse);
    }

    internal double EffectiveWidthResponse => LegacyStrengthResponse switch
    {
        BrushStrengthResponse.Opacity or BrushStrengthResponse.PerlinOpacity => 0,
        _ => WidthResponse
    };

    internal double EffectiveOpacityResponse => LegacyStrengthResponse switch
    {
        BrushStrengthResponse.Opacity or BrushStrengthResponse.PerlinOpacity => 1,
        _ => OpacityResponse
    };

    internal bool EffectiveUsePerlinOpacity =>
        LegacyStrengthResponse == BrushStrengthResponse.PerlinOpacity || UsePerlinOpacity;

    public ParametricBrushDefinition WithoutLegacyStrengthResponse() => LegacyStrengthResponse switch
    {
        BrushStrengthResponse.Width => this with
        {
            WidthResponse = 1,
            OpacityResponse = 0,
            UsePerlinOpacity = false,
            LegacyStrengthResponse = null
        },
        BrushStrengthResponse.Opacity => this with
        {
            WidthResponse = 0,
            OpacityResponse = 1,
            UsePerlinOpacity = false,
            LegacyStrengthResponse = null
        },
        BrushStrengthResponse.PerlinOpacity => this with
        {
            WidthResponse = 0,
            OpacityResponse = 1,
            UsePerlinOpacity = true,
            LegacyStrengthResponse = null
        },
        null => this,
        _ => throw new ArgumentOutOfRangeException(nameof(LegacyStrengthResponse))
    };

    public double AspectRatio { get; init; } = 1;

    public double AngleDegrees { get; init; }

    public double FollowDirection { get; init; } = 1;

    public double Spacing { get; init; } = 0.18;

    public double Flow { get; init; } = 1;

    public double WidthVariation { get; init; }

    public double Variation { get; init; }

    /// <summary>Maximum perpendicular offset as a fraction of the dab diameter.</summary>
    public double Scatter { get; init; }

    /// <summary>Maximum deterministic per-dab angular variation in degrees.</summary>
    public double AngleVariationDegrees { get; init; }

    public int RakeCount { get; init; } = 5;

    public int Seed { get; init; } = 1;

    public AlphaBrushMaterial Material { get; init; } = new();

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Id.Length, 256);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Name.Length, 128);
        if (!Enum.IsDefined(Shape))
        {
            throw new ArgumentOutOfRangeException(nameof(Shape));
        }

        if (!Enum.IsDefined(RenderMode))
        {
            throw new ArgumentOutOfRangeException(nameof(RenderMode));
        }

        ValidateRange(SizeMultiplier, 0.1, 8, nameof(SizeMultiplier));
        ValidateRange(ProceduralMaskStrength, 0, 1, nameof(ProceduralMaskStrength));
        ValidateRange(WidthResponse, 0, 1, nameof(WidthResponse));
        ValidateRange(WidthResponseGamma, 0.1, 10, nameof(WidthResponseGamma));
        ValidateRange(OpacityResponse, 0, 1, nameof(OpacityResponse));
        ValidateRange(OpacityResponseGamma, 0.1, 10, nameof(OpacityResponseGamma));
        if (LegacyStrengthResponse is not null && !Enum.IsDefined(LegacyStrengthResponse.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(LegacyStrengthResponse));
        }

        if ((EffectiveOpacityResponse > 0 || EffectiveUsePerlinOpacity)
            && RenderMode != BrushRenderMode.ParametricAlpha)
        {
            throw new ArgumentException("Opacity modulation requires parametric alpha rendering.");
        }

        ValidateRange(ContainmentScale, 0.05, 4, nameof(ContainmentScale));
        if (ContainmentBrush is { } mask)
        {
            if (mask.ContainmentBrush is not null) throw new ArgumentException("A containment brush cannot contain another mask.");
            mask.Validate();
        }
        ValidateRange(PressIn, 0, 1, nameof(PressIn));
        ValidateRange(LiftOut, 0, 1, nameof(LiftOut));
        ValidateRange(EndSize, 0, 1, nameof(EndSize));
        ValidateRange(EndOpacity, 0, 1, nameof(EndOpacity));
        ValidateRange(MixerPickup, 0, 1, nameof(MixerPickup));
        ValidateRange(MixerCarry, 0.05, 12, nameof(MixerCarry));
        if (AlternateTips is { } tips)
        {
            if (tips.Length > 32 || SampledTip is null) throw new ArgumentException("Invalid alternate tips.");
            foreach (var tip in tips)
            {
                if (tip is null || tip.Width != SampledTip.Width || tip.Height != SampledTip.Height)
                    throw new ArgumentException("Alternate tips must match the primary tip dimensions.");
                tip.Validate();
            }
        }
        if (SampledTip is not null)
        {
            if (RenderMode != BrushRenderMode.ParametricAlpha)
            {
                throw new ArgumentException("A sampled brush tip requires parametric alpha rendering.");
            }
            SampledTip.Validate();
        }

        ValidateRange(AspectRatio, 0.05, 1, nameof(AspectRatio));
        ValidateRange(AngleDegrees, -180, 180, nameof(AngleDegrees));
        ValidateRange(FollowDirection, 0, 1, nameof(FollowDirection));
        ValidateRange(Spacing, 0.02, 2, nameof(Spacing));
        ValidateRange(Flow, 0, 1, nameof(Flow));
        ValidateRange(WidthVariation, 0, 1, nameof(WidthVariation));
        ValidateRange(Variation, 0, 1, nameof(Variation));
        ValidateRange(Scatter, 0, 2, nameof(Scatter));
        ValidateRange(AngleVariationDegrees, 0, 180, nameof(AngleVariationDegrees));
        if ((Scatter > 0 || AngleVariationDegrees > 0) && RenderMode != BrushRenderMode.ParametricAlpha)
        {
            throw new ArgumentException("Scatter and angle variation require parametric alpha rendering.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(RakeCount, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(RakeCount, 32);
        ArgumentNullException.ThrowIfNull(Material);
        Material.Validate();
    }

    private static void ValidateRange(double value, double minimum, double maximum, string parameterName)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(parameterName, value, $"Value must be finite and in the range {minimum}..{maximum}.");
        }
    }

    public static IReadOnlyList<ParametricBrushDefinition> CreateDefaults() => BasePresets()
        .Select(preset => preset.EndSize > 0 || preset.EndOpacity > 0 ? preset : preset.WithPresetPressure()).ToArray();

    internal static ParametricBrushDefinition RectangleOpacity() =>
        new()
        {
            Id = "rectangle-opacity",
            Name = "Rectangle Opacity",
            Shape = ParametricBrushShape.Rectangle,
            RenderMode = BrushRenderMode.ParametricAlpha,
            WidthResponse = 0,
            OpacityResponse = 1,
            AspectRatio = 0.4,
            Spacing = 0.1,
            Material = new AlphaBrushMaterial { Hardness = 1 }
        };

    private static ParametricBrushDefinition[] BasePresets() =>
    [
        new(),
        new()
        {
            Id = "flat-soft",
            Name = "Flat Soft",
            Shape = ParametricBrushShape.Flat,
            AspectRatio = 0.38,
            Spacing = 0.12,
            Flow = 0.9,
            Variation = 0.06,
            Seed = 17
        },
        new()
        {
            Id = "chisel-calligraphy",
            Name = "Chisel Calligraphy",
            Shape = ParametricBrushShape.Chisel,
            AspectRatio = 0.24,
            AngleDegrees = -35,
            FollowDirection = 0,
            Spacing = 0.1,
            Flow = 0.95,
            Variation = 0.03,
            Seed = 29
        },
        new()
        {
            Id = "dry-rake",
            Name = "Dry Rake",
            Shape = ParametricBrushShape.Rake,
            AspectRatio = 0.7,
            Spacing = 0.1,
            Flow = 0.68,
            Variation = 0.22,
            RakeCount = 7,
            Seed = 43
        },
        new()
        {
            Id = "round-clean-alpha",
            Name = "Round Clean (Alpha)",
            RenderMode = BrushRenderMode.ParametricAlpha
        },
        new()
        {
            Id = "flat-soft-alpha",
            Name = "Flat Soft (Alpha)",
            Shape = ParametricBrushShape.Flat,
            RenderMode = BrushRenderMode.ParametricAlpha,
            AspectRatio = 0.38,
            Spacing = 0.12,
            Flow = 0.9,
            Variation = 0.06,
            Seed = 17,
            Material = new AlphaBrushMaterial
            {
                Hardness = 0.42,
                Texture = 0.18,
                AlphaVariation = 0.08,
                AlphaLow = 0.02,
                AlphaHigh = 0.92,
                AlphaGamma = 0.9
            }
        },
        new()
        {
            Id = "chisel-calligraphy-alpha",
            Name = "Chisel Calligraphy (Alpha)",
            Shape = ParametricBrushShape.Chisel,
            RenderMode = BrushRenderMode.ParametricAlpha,
            AspectRatio = 0.24,
            AngleDegrees = -35,
            FollowDirection = 0,
            Spacing = 0.1,
            Flow = 0.95,
            Variation = 0.03,
            Seed = 29,
            Material = new AlphaBrushMaterial
            {
                Hardness = 0.88,
                Texture = 0.15,
                EdgeRoughness = 0.025,
                AlphaVariation = 0.04
            }
        },
        new()
        {
            Id = "dry-rake-alpha",
            Name = "Dry Rake (Alpha)",
            Shape = ParametricBrushShape.Rake,
            RenderMode = BrushRenderMode.ParametricAlpha,
            AspectRatio = 0.7,
            Spacing = 0.1,
            Flow = 0.68,
            Variation = 0.22,
            RakeCount = 7,
            Seed = 43,
            Material = new AlphaBrushMaterial
            {
                Hardness = 0.72,
                Texture = 0.72,
                Grain = 0.65,
                Dryness = 0.62,
                EdgeRoughness = 0.08,
                PaintLoad = 0.84,
                LoadDecay = 0.28,
                AlphaVariation = 0.2,
                AlphaLow = 0.08,
                AlphaHigh = 0.84,
                AlphaGamma = 1.12
            }
        },
        RectangleOpacity(),
        new()
        {
            Id = "perlin-bristles",
            Name = "Perlin Bristles",
            Shape = ParametricBrushShape.Rectangle,
            RenderMode = BrushRenderMode.ParametricAlpha,
            WidthResponse = 0,
            OpacityResponse = 1,
            UsePerlinOpacity = true,
            AspectRatio = 0.4,
            Spacing = 0.1,
            Seed = 71,
            EnableTexture = true,
            Material = new AlphaBrushMaterial { Hardness = 1, BristleScale = 0.12 }
        },
        .. NaturalMediaBrushPresets.Create()
    ];

    private static double Lerp(double first, double second, double amount) =>
        first + ((second - first) * amount);

    internal double GetWidthVariationScale(double position, int strokeId)
    {
        if (WidthVariation <= 1e-9)
        {
            return 1;
        }

        int strokeSeed = unchecked(Seed ^ (strokeId * (int)0x9E3779B9u) ^ (int)0x6C8E9CF5u);
        double noise = SmoothNoise(position, strokeSeed);
        return 1 + (noise * WidthVariation * 0.18);
    }

    internal double MaximumWidthVariationScale => 1 + (WidthVariation * 0.18);

    private static double SmoothNoise(double position, int seed)
    {
        int first = (int)Math.Floor(position);
        double fraction = position - first;
        double smooth = fraction * fraction * fraction * ((fraction * ((fraction * 6) - 15)) + 10);
        return Lerp(HashNoise(first, seed), HashNoise(first + 1, seed), smooth);
    }

    private static double HashNoise(int position, int seed)
    {
        unchecked
        {
            uint value = (uint)position;
            value ^= (uint)seed * 0x9E3779B9u;
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return (value / (double)uint.MaxValue * 2) - 1;
        }
    }
}
