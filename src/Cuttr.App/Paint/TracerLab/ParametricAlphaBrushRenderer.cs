using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TracerLab.Imaging.Regions;
using TracerLab.Imaging.Smudge;

namespace TracerLab.Imaging.Brushes;

/// <summary>
/// Deterministically deposits analytic SDF tips into a cropped premultiplied-alpha
/// raster. Stroke geometry remains the editable source of truth; this is a cache.
/// </summary>
public static class ParametricAlphaBrushRenderer
{
    private const double AntialiasWidth = 0.75;
    private const int MaximumDabs = 250_000;
    private const int RasterTileSize = 64;
    private const long MinimumParallelPixelVisits = 128 * 1024;
    private const int MinimumParallelResolvePixels = 256 * 1024;
    private const long MaximumTileAssignments = 4 * 1024 * 1024;

    public static RegionBrushStrokeRaster? Render(
        RegionBrushStroke stroke,
        ParametricBrushDefinition brush,
        double documentWidth,
        double documentHeight,
        CancellationToken cancellationToken = default,
        double sizeMultiplier = 1,
        int maximumWorkers = 1,
        double resolutionScale = 1) => RenderCore(stroke, brush, documentWidth, documentHeight,
            cancellationToken, sizeMultiplier, maximumWorkers, resolutionScale, 1);

    private static RegionBrushStrokeRaster? RenderCore(RegionBrushStroke stroke, ParametricBrushDefinition brush,
        double documentWidth, double documentHeight, CancellationToken cancellationToken, double sizeMultiplier,
        int maximumWorkers, double resolutionScale, double footprintScale)
    {
        ArgumentNullException.ThrowIfNull(stroke);
        ArgumentNullException.ThrowIfNull(brush);
        brush.Validate();
        if (!double.IsFinite(sizeMultiplier) || sizeMultiplier < 1 || sizeMultiplier > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeMultiplier));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumWorkers, 1);
        if (!double.IsFinite(resolutionScale) || resolutionScale < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(resolutionScale));
        }
        if (brush.RenderMode == BrushRenderMode.Vector && (brush.ContainmentBrush is not null || brush.Material.PaperSubtract > 0))
            brush = brush with { RenderMode = BrushRenderMode.ParametricAlpha };
        if (brush.RenderMode != BrushRenderMode.ParametricAlpha
            || stroke.Centerline.Count == 0
            || stroke.Diameters.Count != stroke.Centerline.Count
            || documentWidth <= 0
            || documentHeight <= 0)
        {
            return null;
        }

        RegionBrushStroke renderStroke = resolutionScale == 1
            ? stroke
            : ScaleStroke(stroke, resolutionScale);
        AlphaBrushMaterial material = brush.Material;
        if (!brush.EnableTexture)
        {
            material = material with { Texture = 0, Grain = 0, TextureStretch = 1, SoftGrainOverlay = 0, EdgeSpeckles = 0, DirectionalOverlay = 0, PressureGrain = 0, SpeedDryness = 0, EdgeRoughness = 0, AlphaVariation = 0 };
        }
        if (resolutionScale != 1)
        {
            material = material with { GrainScale = material.GrainScale * resolutionScale, SoftGrainScale = material.SoftGrainScale * resolutionScale };
        }
        ParametricBrushDefinition renderBrush = brush with { Material = material };
        double renderDocumentWidth = checked(documentWidth * resolutionScale);
        double renderDocumentHeight = checked(documentHeight * resolutionScale);
        List<Dab> dabs = SampleStroke(
            renderStroke, renderBrush, cancellationToken, sizeMultiplier * footprintScale, resolutionScale);
        if (dabs.Count == 0)
        {
            return null;
        }

        double maximumRadius = dabs.Max(dab => GetBoundingRadius(dab, renderBrush));
        double padding = maximumRadius * (1 + renderBrush.Material.EdgeRoughness) + 2;
        int left = Math.Max(0, (int)Math.Floor(dabs.Min(dab => dab.Position.X) - padding));
        int top = Math.Max(0, (int)Math.Floor(dabs.Min(dab => dab.Position.Y) - padding));
        int right = Math.Min((int)Math.Ceiling(renderDocumentWidth),
            (int)Math.Ceiling(dabs.Max(dab => dab.Position.X) + padding));
        int bottom = Math.Min((int)Math.Ceiling(renderDocumentHeight),
            (int)Math.Ceiling(dabs.Max(dab => dab.Position.Y) + padding));
        int width = right - left;
        int height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        float[] opticalDepth = new float[checked(width * height)];
        bool colored = renderStroke.ColorRamp is { Colors.Count: > 0 };
        float[]? colorRed = colored ? new float[opticalDepth.Length] : null;
        float[]? colorGreen = colored ? new float[opticalDepth.Length] : null;
        float[]? colorBlue = colored ? new float[opticalDepth.Length] : null;
        float[]? colorAlpha = colored ? new float[opticalDepth.Length] : null;
        int strokeSeed = unchecked(brush.Seed ^ (stroke.Id * (int)0x9E3779B9u));
        SeededPerlinNoise edgeNoise = new(unchecked(strokeSeed ^ (int)0xA511E9B3u));
        SeededPerlinNoise bristleNoise = new(unchecked(strokeSeed ^ (int)0x63D83595u));
        SeededPerlinNoise paperNoise = new(unchecked(brush.Seed ^ (int)0xC2B2AE35u));
        SeededPerlinNoise alphaNoise = new(unchecked(strokeSeed ^ (int)0x27D4EB2Fu));

        DepositDabs(
            dabs,
            renderStroke,
            renderBrush,
            left,
            top,
            width,
            height,
            opticalDepth,
            colorRed,
            colorGreen,
            colorBlue,
            colorAlpha,
            edgeNoise,
            bristleNoise,
            paperNoise,
            alphaNoise,
            maximumWorkers,
            cancellationToken);

        byte[] pixels = ResolvePixels(
            opticalDepth,
            colorRed,
            colorGreen,
            colorBlue,
            colorAlpha,
            renderStroke.PaintColor,
            renderStroke.FreeDrawingDynamics?.DabMode == StrokeDabMode.Uniform,
            maximumWorkers,
            cancellationToken);
        if (material.PaperSubtract > 0)
            SubtractPaper(pixels, left, top, width, material, resolutionScale, cancellationToken);
        if (brush.ContainmentBrush is { } mask)
        {
            var maskBrush = mask with { RenderMode = BrushRenderMode.ParametricAlpha,
                SizeMultiplier = brush.SizeMultiplier };
            var maskStroke = stroke with { ColorRamp = null, PaintColor = Colors.White,
                FreeDrawingDynamics = (stroke.FreeDrawingDynamics ?? FreeDrawingBrushDynamics.Default) with { DabMode = StrokeDabMode.Uniform } };
            var boundary = RenderCore(maskStroke, maskBrush, documentWidth, documentHeight,
                cancellationToken, sizeMultiplier, maximumWorkers, resolutionScale, brush.ContainmentScale);
            IntersectWithMask(pixels, left, top, width, boundary, resolutionScale, cancellationToken);
        }
        BitmapSource bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32,
            null,
            pixels,
            checked(width * 4));
        bitmap.Freeze();
        return new RegionBrushStrokeRaster(bitmap, new Rect(
            left / resolutionScale,
            top / resolutionScale,
            width / resolutionScale,
            height / resolutionScale));
    }

    private static void SubtractPaper(byte[] pixels, int left, int top, int width,
        AlphaBrushMaterial material, double resolutionScale, CancellationToken token)
    {
        // All strokes see the same sheet, including strokes using different pigment seeds.
        var paper = new SeededPerlinNoise(6833);
        double scale = resolutionScale * material.PaperScale;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if ((index & 65535) == 0) token.ThrowIfCancellationRequested();
            int oldAlpha = pixels[index + 3];
            if (oldAlpha == 0) continue;
            int p = index / 4;
            double x = (left + p % width + 0.5) / scale, y = (top + p / width + 0.5) / scale;
            double tooth = material.PaperSurface == PaperSurface.Classic
                ? SmoothStep(0.42, 0.69, ToUnit(Fbm(paper, x, y, 3)))
                : PaperTexture.Sample(material.PaperSurface, paper, x, y);
            int alpha = Math.Max(0, oldAlpha - (int)Math.Round(255 * material.PaperSubtract * tooth));
            for (int channel = 0; channel < 3; channel++)
                pixels[index + channel] = (byte)((pixels[index + channel] * alpha + oldAlpha / 2) / oldAlpha);
            pixels[index + 3] = (byte)alpha;
        }
    }

    private static void IntersectWithMask(byte[] pixels, int left, int top, int width,
        RegionBrushStrokeRaster? boundary, double resolutionScale, CancellationToken token)
    {
        if (boundary is null) { Array.Clear(pixels); return; }
        BitmapSource bitmap = boundary.Bitmap;
        int dx = left - (int)Math.Round(boundary.DocumentBounds.Left * resolutionScale);
        int dy = top - (int)Math.Round(boundary.DocumentBounds.Top * resolutionScale);
        int maskWidth = bitmap.PixelWidth, maskHeight = bitmap.PixelHeight;
        byte[] mask = new byte[checked(maskWidth * maskHeight * 4)];
        bitmap.CopyPixels(mask, maskWidth * 4, 0);
        for (int y = 0; y < pixels.Length / 4 / width; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int mx = x + dx, my = y + dy;
                if ((uint)mx < (uint)maskWidth && (uint)my < (uint)maskHeight
                    && mask[4 * (my * maskWidth + mx) + 3] != 0) continue;
                Array.Clear(pixels, (y * width + x) * 4, 4);
            }
        }
    }

    private static RegionBrushStroke ScaleStroke(RegionBrushStroke stroke, double scale)
    {
        Point[] centerline = stroke.Centerline
            .Select(point => new Point(point.X * scale, point.Y * scale))
            .ToArray();
        double[] distances = stroke.CumulativeDistances.Select(value => value * scale).ToArray();
        return stroke with
        {
            Centerline = Array.AsReadOnly(centerline),
            CumulativeDistances = Array.AsReadOnly(distances),
            Length = stroke.Length * scale,
            AlphaRaster = null
        };
    }

    private static void DepositDabs(
        IReadOnlyList<Dab> dabs,
        RegionBrushStroke stroke,
        ParametricBrushDefinition brush,
        int layerLeft,
        int layerTop,
        int layerWidth,
        int layerHeight,
        float[] opticalDepth,
        float[]? colorRed,
        float[]? colorGreen,
        float[]? colorBlue,
        float[]? colorAlpha,
        SeededPerlinNoise edgeNoise,
        SeededPerlinNoise bristleNoise,
        SeededPerlinNoise paperNoise,
        SeededPerlinNoise alphaNoise,
        int maximumWorkers,
        CancellationToken cancellationToken)
    {
        var warp = brush.Material.TextureStretch > 1 && stroke.Centerline.Count > 1
            ? new StrokeTextureWarp(stroke, dabs, layerWidth, layerHeight) : null;
        if (maximumWorkers == 1)
        {
            for (int dabIndex = 0; dabIndex < dabs.Count; dabIndex++)
            {
                if ((dabIndex & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                DabPixelBounds dabBounds = GetPixelBounds(
                    dabs[dabIndex], brush, layerLeft, layerTop, layerWidth, layerHeight);
                DepositDab(dabs[dabIndex], dabBounds, dabBounds, stroke, brush,
                    layerLeft, layerTop, layerWidth, opticalDepth,
                    colorRed, colorGreen, colorBlue, colorAlpha,
                    edgeNoise, bristleNoise, paperNoise, alphaNoise, warp);
            }
            return;
        }

        DabPixelBounds[] bounds = new DabPixelBounds[dabs.Count];
        long pixelVisits = 0;
        for (int dabIndex = 0; dabIndex < dabs.Count; dabIndex++)
        {
            if ((dabIndex & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            DabPixelBounds dabBounds = GetPixelBounds(
                dabs[dabIndex], brush, layerLeft, layerTop, layerWidth, layerHeight);
            bounds[dabIndex] = dabBounds;
            pixelVisits = Math.Min(long.MaxValue,
                pixelVisits + ((long)dabBounds.Width * dabBounds.Height));
        }

        if (pixelVisits < MinimumParallelPixelVisits)
        {
            DepositSerial();
            return;
        }

        int tileColumnCount = (layerWidth + RasterTileSize - 1) / RasterTileSize;
        long tileAssignmentCount = 0;
        foreach (DabPixelBounds dabBounds in bounds)
        {
            if (dabBounds.IsEmpty) continue;
            long columns = (dabBounds.Right / RasterTileSize) - (dabBounds.Left / RasterTileSize) + 1L;
            long rows = (dabBounds.Bottom / RasterTileSize) - (dabBounds.Top / RasterTileSize) + 1L;
            tileAssignmentCount += columns * rows;
            if (tileAssignmentCount > MaximumTileAssignments)
            {
                DepositSerial();
                return;
            }
        }

        Dictionary<int, List<int>> tileDabs = [];
        for (int dabIndex = 0; dabIndex < bounds.Length; dabIndex++)
        {
            if ((dabIndex & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            DabPixelBounds dabBounds = bounds[dabIndex];
            if (dabBounds.IsEmpty) continue;
            int firstTileX = dabBounds.Left / RasterTileSize;
            int lastTileX = dabBounds.Right / RasterTileSize;
            int firstTileY = dabBounds.Top / RasterTileSize;
            int lastTileY = dabBounds.Bottom / RasterTileSize;
            for (int tileY = firstTileY; tileY <= lastTileY; tileY++)
            for (int tileX = firstTileX; tileX <= lastTileX; tileX++)
            {
                int tileId = (tileY * tileColumnCount) + tileX;
                if (!tileDabs.TryGetValue(tileId, out List<int>? indices))
                {
                    indices = [];
                    tileDabs.Add(tileId, indices);
                }
                indices.Add(dabIndex);
            }
        }

        if (tileDabs.Count < 2)
        {
            DepositSerial();
            return;
        }

        Parallel.ForEach(tileDabs,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = maximumWorkers },
            tileWork =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                int tileX = tileWork.Key % tileColumnCount;
                int tileY = tileWork.Key / tileColumnCount;
                DabPixelBounds tileBounds = new(
                    tileX * RasterTileSize,
                    tileY * RasterTileSize,
                    Math.Min(layerWidth - 1, ((tileX + 1) * RasterTileSize) - 1),
                    Math.Min(layerHeight - 1, ((tileY + 1) * RasterTileSize) - 1));
                foreach (int dabIndex in tileWork.Value)
                {
                    DepositDab(dabs[dabIndex], bounds[dabIndex], tileBounds, stroke, brush,
                        layerLeft, layerTop, layerWidth, opticalDepth,
                        colorRed, colorGreen, colorBlue, colorAlpha,
                        edgeNoise, bristleNoise, paperNoise, alphaNoise, warp);
                }
            });

        void DepositSerial()
        {
            for (int dabIndex = 0; dabIndex < dabs.Count; dabIndex++)
            {
                if ((dabIndex & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                DepositDab(dabs[dabIndex], bounds[dabIndex], bounds[dabIndex], stroke, brush,
                    layerLeft, layerTop, layerWidth, opticalDepth,
                    colorRed, colorGreen, colorBlue, colorAlpha,
                    edgeNoise, bristleNoise, paperNoise, alphaNoise, warp);
            }
        }
    }

    private static List<Dab> SampleStroke(
        RegionBrushStroke stroke,
        ParametricBrushDefinition brush,
        CancellationToken cancellationToken,
        double sizeMultiplier,
        double resolutionScale)
    {
        List<Dab> result = [];
        bool singlePoint = stroke.Centerline.Count == 1;
        if ((!singlePoint && stroke.Length <= 1e-9) || stroke.CumulativeDistances.Count != stroke.Centerline.Count)
        {
            return result;
        }

        double maximumFootprint = stroke.Diameters.Count == 0
            ? 0
            : stroke.Diameters.Max(diameter =>
                brush.GetFootprintDiameter(diameter, sizeMultiplier) * resolutionScale);
        double widthVariationScale = Math.Max(4 * resolutionScale, maximumFootprint * 3);
        double distance = 0;
        int segmentIndex = 0;
        for (int dabIndex = 0; distance <= stroke.Length + 1e-9 && dabIndex < MaximumDabs; dabIndex++)
        {
            if ((dabIndex & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            while (segmentIndex < stroke.CumulativeDistances.Count - 2
                   && stroke.CumulativeDistances[segmentIndex + 1] < distance)
            {
                segmentIndex++;
            }

            double segmentStart = stroke.CumulativeDistances[segmentIndex];
            int nextIndex = singlePoint ? segmentIndex : segmentIndex + 1;
            double segmentEnd = stroke.CumulativeDistances[nextIndex];
            double amount = segmentEnd - segmentStart <= 1e-12
                ? 0
                : Math.Clamp((distance - segmentStart) / (segmentEnd - segmentStart), 0, 1);
            Point position = stroke.Centerline[segmentIndex]
                + ((stroke.Centerline[nextIndex] - stroke.Centerline[segmentIndex]) * amount);
            double diameter = Lerp(stroke.Diameters[segmentIndex], stroke.Diameters[nextIndex], amount);
            Vector tangent = stroke.Centerline[nextIndex] - stroke.Centerline[segmentIndex];
            if (tangent.LengthSquared <= 1e-12)
            {
                tangent = new Vector(1, 0);
            }
            else
            {
                tangent.Normalize();
            }

            double progress = singlePoint ? 0 : Math.Clamp(distance / stroke.Length, 0, 1);
            FreeDrawingBrushDynamics? dynamics = stroke.FreeDrawingDynamics;
            StrokePenSample pen = stroke.PenInput?.At(progress) ?? new StrokePenSample(progress, 1);
            double widthProfile = dynamics?.WidthAt(singlePoint ? 0.5 : progress, singlePoint, pen.Pressure) ?? 1;
            double pressureLoss = stroke.ApplyStrokePressure && !singlePoint ? 1 - brush.StrokePressure(progress) : 0;
            double modulationLoss = 1 - (dynamics?.StrengthAt(singlePoint ? 0.5 : progress, brush.Seed, stroke.Id) ?? 1);
            widthProfile *= (1 - brush.EndSize * pressureLoss) * (1 - brush.StrengthToSize * modulationLoss);
            // A recorded pressure is independent of the preset's geometric taper.
            double inputPressure = stroke.PenInput is not null && !pen.PointerOnly ? pen.Pressure : 1 - pressureLoss;
            double contactPressure = inputPressure * (1 - modulationLoss);
            double pressureGrain = brush.Material.PressureGrain;
            widthProfile *= Lerp(1, 0.22 + 0.78 * Math.Sqrt(pen.Pressure), pressureGrain);
            double speedEffect = 0;
            if (brush.Material.SpeedDryness > 0)
            {
                double speed = (stroke.PenInput?.SpeedAt(progress, stroke.Length / resolutionScale) ?? StrokePenInput.ReferenceSpeed)
                    * (dynamics?.SpeedScale ?? 1);
                speedEffect = Math.Clamp(Math.Log2(speed / StrokePenInput.ReferenceSpeed) / 2, -1, 1)
                    * brush.Material.SpeedDryness;
            }
            double actualDiameter = widthProfile * brush.GetFootprintDiameter(diameter, sizeMultiplier) * resolutionScale
                * brush.GetWidthVariationScale(distance / widthVariationScale, stroke.Id);
            double strength = brush.GetOpacityStrength(diameter) * (1 - brush.EndOpacity * pressureLoss)
                * (1 - brush.StrengthToOpacity * modulationLoss);
            strength *= Lerp(1, 0.16 + 0.84 * Math.Pow(contactPressure, 1.25), pressureGrain)
                * (1 - 0.58 * Math.Max(0, speedEffect));
            // Stretched inserts follow bends with short overlapping contacts. Sparse stamp
            // spacing still controls brushes at their original, unstretched setting.
            double spacing = brush.Material.TextureStretch > 1 ? Math.Min(brush.Spacing, 0.065) : brush.Spacing;
            double step = Math.Max(0.25 * resolutionScale, Math.Max(resolutionScale, actualDiameter) * spacing);
            if (actualDiameter > 1e-4)
            {
                double angle = GetBrushAngle(tangent, brush);
                if (dynamics is { TiltToAngle: > 0 } && pen.TiltX is double tiltX && pen.TiltY is double tiltY
                    && tiltX * tiltX + tiltY * tiltY > 1e-6)
                {
                    double tiltAngle = Math.Atan2(tiltY, tiltX);
                    angle += Math.IEEERemainder(tiltAngle - angle, 2 * Math.PI) * dynamics.TiltToAngle;
                }
                angle += DegreesToRadians(SignedHash(brush.Seed, stroke.Id, dabIndex, 0xA511E9B3u)
                    * brush.AngleVariationDegrees);
                Point dabPosition = position;
                if (brush.Scatter > 1e-9)
                {
                    double offset = SignedHash(brush.Seed, stroke.Id, dabIndex, 0x63D83595u)
                        * actualDiameter * brush.Scatter;
                    dabPosition += new Vector(-tangent.Y * offset, tangent.X * offset);
                }

                double majorRadius;
                double minorRadius;
                if (brush.SampledTip is { } sampledTip)
                {
                    double maximumDimension = Math.Max(sampledTip.Width, sampledTip.Height);
                    majorRadius = actualDiameter * 0.5 * sampledTip.Width / maximumDimension;
                    minorRadius = actualDiameter * 0.5 * sampledTip.Height / maximumDimension * brush.AspectRatio;
                }
                else
                {
                    majorRadius = actualDiameter * 0.5;
                    minorRadius = majorRadius * (brush.Shape == ParametricBrushShape.Round ? 1 : brush.AspectRatio);
                }
                StrokeDabMode mode = dynamics?.DabMode ?? StrokeDabMode.Legacy;
                double contactDiameter = brush.Shape == ParametricBrushShape.Rake && brush.SampledTip is null
                    ? 2 * GetRakeBristleRadius(majorRadius, minorRadius, brush.RakeCount) : actualDiameter;
                double depositionScale = mode == StrokeDabMode.Legacy
                    ? Math.Clamp((step / Math.Max(contactDiameter, 0.5)) * 1.5, 0.04, 1) : 1;
                int tipIndex = 0;
                if (brush.AlternateTips is { Length: > 0 } tips)
                    tipIndex = Math.Min(tips.Length, (int)((SignedHash(brush.Seed, stroke.Id, dabIndex, 0xA7C13D59u) + 1) * 0.5 * (tips.Length + 1)));
                result.Add(new Dab(
                    tipIndex, dabPosition, position, maximumFootprint, contactPressure, speedEffect,
                    angle,
                    majorRadius,
                    Math.Max(0.02, minorRadius),
                    distance,
                    progress,
                    depositionScale,
                    strength,
                    tangent,
                    ResolveDabColor(stroke, progress),
                    mode,
                    1 - (dynamics?.PressureToFlow ?? 0) * (1 - pen.Pressure)));
            }

            if (distance >= stroke.Length)
            {
                break;
            }

            distance = Math.Min(stroke.Length, distance + step);
        }

        return result;
    }

    private static void DepositDab(
        Dab dab,
        DabPixelBounds dabBounds,
        DabPixelBounds clipBounds,
        RegionBrushStroke stroke,
        ParametricBrushDefinition brush,
        int layerLeft,
        int layerTop,
        int layerWidth,
        float[] opticalDepth,
        float[]? colorRed,
        float[]? colorGreen,
        float[]? colorBlue,
        float[]? colorAlpha,
        SeededPerlinNoise edgeNoise,
        SeededPerlinNoise bristleNoise,
        SeededPerlinNoise paperNoise,
        SeededPerlinNoise alphaNoise,
        StrokeTextureWarp? warp)
    {
        AlphaBrushMaterial material = brush.Material;
        if (dab.Strength <= 1e-9) return;
        DabPixelBounds workBounds = dabBounds.Intersect(clipBounds);
        if (workBounds.IsEmpty) return;
        if (IsCleanRoundBrush(brush))
        {
            DepositCleanRoundDab(
                dab, workBounds, brush, layerLeft, layerTop, layerWidth, opticalDepth,
                colorRed, colorGreen, colorBlue, colorAlpha);
            return;
        }
        double cos = Math.Cos(dab.Angle);
        double sin = Math.Sin(dab.Angle);
        // A rake's narrow bristles need a falloff scaled to their own radius.
        double tipRadius = brush.Shape == ParametricBrushShape.Rake
            ? GetRakeBristleRadius(dab.MajorRadius, dab.MinorRadius, brush.RakeCount)
            : dab.MinorRadius;
        double softness = AntialiasWidth + ((1 - material.Hardness) * tipRadius);
        double load = material.PaintLoad * (1 - (material.LoadDecay * dab.Progress));
        Span<double> bristleLoads = brush.Shape == ParametricBrushShape.Rake && brush.SampledTip is null
            && material.AlphaVariation > 1e-9 ? stackalloc double[brush.RakeCount] : [];
        for (int lane = 0; lane < bristleLoads.Length; lane++)
            bristleLoads[lane] = 1 + 0.5 * material.AlphaVariation * SignedHash(brush.Seed, stroke.Id, lane, 0x45D9F3Bu);
        // Extra pigment deepens covered fibers without widening their contact patch.
        double pigmentDepth = Math.Max(1, load);
        double paperThreshold = 0.24 + (material.Dryness * 0.5) + (material.LoadDecay * dab.Progress * 0.12);
        double midPressure = 4 * dab.ContactPressure * (1 - dab.ContactPressure);
        double grain = material.Grain * Lerp(1, 0.13 + 0.87 * midPressure, material.PressureGrain);
        grain = Math.Clamp(grain + 0.23 * dab.SpeedEffect, 0, 1);
        paperThreshold += 0.13 * dab.SpeedEffect;
        double alphaModulation = 1;
        if (material.AlphaVariation > 1e-9)
        {
            double alphaNoiseScale = Math.Max(4, dab.MajorRadius * 6);
            double strokeAlphaNoise = ToUnit(alphaNoise.Sample(dab.Distance / alphaNoiseScale, stroke.Id * 0.173));
            alphaModulation = Lerp(1, 0.35 + (0.65 * strokeAlphaNoise), material.AlphaVariation);
        }

        double stretch = material.TextureStretch;
        double stretchMix = (1 - 1 / stretch) * SmoothStep(0, Math.Max(0.1, dab.MajorRadius),
            Math.Min(dab.Distance, stroke.Length - dab.Distance));
        double acrossOffset = Vector.Multiply(dab.Position - dab.PathPosition, new Vector(-dab.Tangent.Y, dab.Tangent.X));
        double phase = 0.5 + 0.38 * SignedHash(brush.Seed, stroke.Id, 0, 0x3BD329AFu);
        double glazeLoad = material.SoftGrainOverlay * dab.DepositionScale * brush.Flow * dab.FlowScale
            * Math.Min(1, load) * dab.Strength * (0.24 + 0.76 * midPressure) * (1 - 0.35 * dab.SpeedEffect);
        double directionLoad = material.DirectionalOverlay * dab.DepositionScale * brush.Flow * dab.FlowScale
            * Math.Min(1, load) * dab.Strength * (0.3 + 0.7 * midPressure);
        double wander = directionLoad > 0 ? alphaNoise.Sample(dab.Distance / Math.Max(1, dab.NominalDiameter * 1.8), 3.85) : 0;
        var window = warp?.WindowAt(dab.Distance) ?? default;
        double speckScale = Math.Max(0.5, dab.NominalDiameter * 0.032);
        var activeTip = dab.TipIndex == 0 ? brush.SampledTip : brush.AlternateTips![dab.TipIndex - 1];
        for (int localY = workBounds.Top; localY <= workBounds.Bottom; localY++)
        {
            double documentY = layerTop + localY + 0.5;
            for (int localX = workBounds.Left; localX <= workBounds.Right; localX++)
            {
                double documentX = layerLeft + localX + 0.5;
                double deltaX = documentX - dab.Position.X;
                double deltaY = documentY - dab.Position.Y;
                double brushX = (deltaX * cos) + (deltaY * sin);
                double brushY = (-deltaX * sin) + (deltaY * cos);
                double pathAcross = -deltaX * dab.Tangent.Y + deltaY * dab.Tangent.X + acrossOffset;
                double pathForward = deltaX * dab.Tangent.X + deltaY * dab.Tangent.Y;
                double pathAlong = dab.Distance + pathForward;
                double laneRadius = dab.MajorRadius;
                if (warp is not null && stretchMix > 0)
                {
                    var mapped = warp.At(localY * layerWidth + localX, documentX, documentY, window);
                    pathAlong = mapped.Along;
                    pathAcross = mapped.Across;
                    pathForward = pathAlong - dab.Distance;
                    laneRadius = mapped.Radius;
                }
                double tipCoverage;
                int bristleIndex = -1;
                if (activeTip is { } sampledTip)
                {
                    tipCoverage = EvaluateSampledCoverage(brushX, brushY, dab, sampledTip);
                    if (stretchMix > 0)
                    {
                        // Keep sampling the same fibers as neighboring dabs travel along the curve.
                        // Mirror the tip at row boundaries so long strokes have no texture seam.
                        double lane = pathAcross / Math.Max(0.1, 2 * laneRadius) + 0.5;
                        double advance = phase + pathAlong / Math.Max(0.1, dab.NominalDiameter * stretch);
                        double row = 1 - Math.Abs(1 - (advance - 2 * Math.Floor(advance / 2)));
                        double swept = sampledTip.SampleNormalizedCoverage(lane, 0.12 + 0.76 * row);
                        double nibContact = 1 - SmoothStep(0.18, 0.72, Math.Abs(pathForward) / dab.MinorRadius);
                        tipCoverage = Lerp(tipCoverage, swept * nibContact, stretchMix * 0.78);
                    }
                    if (brush.ProceduralMaskStrength > 1e-9)
                    {
                        double maskDistance = EvaluateSdf(brushX, brushY, dab, brush, tipRadius, out _);
                        double maskCoverage = 1 - SmoothStep(-softness, AntialiasWidth, maskDistance);
                        tipCoverage *= Lerp(1, maskCoverage, brush.ProceduralMaskStrength);
                    }
                    if (material.Hardness < 1)
                    {
                        tipCoverage = SmoothStep((1 - material.Hardness) * 0.65, 1, tipCoverage);
                    }
                    if (material.EdgeRoughness > 1e-9)
                    {
                        double roughnessScale = Math.Max(0.75, material.GrainScale * 0.65);
                        double roughness = Fbm(edgeNoise,
                            documentX / roughnessScale,
                            documentY / roughnessScale,
                            material.NoiseOctaves);
                        tipCoverage = Math.Clamp(tipCoverage + (roughness * material.EdgeRoughness), 0, 1);
                    }
                }
                else
                {
                    double distance = EvaluateSdf(brushX, brushY, dab, brush, tipRadius, out bristleIndex);
                    if (material.EdgeRoughness > 1e-9)
                    {
                        double roughnessScale = Math.Max(0.75, material.GrainScale * 0.65);
                        double roughness = Fbm(
                            edgeNoise,
                            documentX / roughnessScale,
                            documentY / roughnessScale,
                            material.NoiseOctaves);
                        distance += roughness * material.EdgeRoughness * tipRadius;
                    }
                    tipCoverage = 1 - SmoothStep(-softness, AntialiasWidth, distance);
                }
                // Deposit a separate soft grain through the nib, including where the primary tip is empty.
                double glaze = 0;
                if (glazeLoad > 0)
                {
                    double acrossNib = Math.Abs(brushX) / dab.MajorRadius;
                    double alongNib = Math.Abs(brushY) / dab.MinorRadius;
                    double veilContact = 1 - SmoothStep(0.55, 1, Math.Max(acrossNib, alongNib));
                    if (veilContact > 0)
                    {
                        double cloud = ToUnit(Fbm(alphaNoise, documentX / material.SoftGrainScale,
                            documentY / material.SoftGrainScale, 2));
                        glaze = glazeLoad * veilContact * (0.14 + 1.65 * SmoothStep(0.21, 0.77, cloud));
                    }
                }
                if (directionLoad > 0)
                {
                    double u = pathAcross / Math.Max(0.05, laneRadius);
                    double v = pathForward / dab.MinorRadius;
                    if (Math.Abs(u) < 1 && Math.Abs(v) < 1)
                    {
                        double du = (u - 0.43 - 0.27 * wander) / 0.52;
                        double dv = (v - 0.35 + 0.18 * wander) / 0.67;
                        double footprint = 1 - SmoothStep(0.75, 1, Math.Max(Math.Abs(u), Math.Abs(v)));
                        glaze += directionLoad * footprint * Math.Exp(-1.6 * (du * du + dv * dv));
                    }
                }
                if (material.EdgeSpeckles > 0)
                {
                    double side = pathAcross / Math.Max(0.05, laneRadius);
                    double rim = Math.Abs(side);
                    if (rim is > 0.59 and < 1.16 && Math.Abs(pathForward) < dab.MinorRadius * 0.77)
                    {
                        double patch = SmoothStep(0.34, 0.70, ToUnit(bristleNoise.Sample(
                            pathAlong / (speckScale * 29), 2.3 + Math.Sign(side) * 4.6)));
                        double outer = 0.78 + 0.31 * patch;
                        double band = SmoothStep(0.59, 0.78, rim) * (1 - SmoothStep(outer, outer + 0.055, rim));
                        double dot = Speck(documentX / speckScale, documentY / speckScale, stroke.Id ^ brush.Seed);
                        double drag = Speck(pathAcross / (speckScale * 0.74), pathAlong / (speckScale * 3.8), brush.Seed + stroke.Id + 73, dragged: true);
                        glaze += material.EdgeSpeckles * band * patch * (2 + 4 * patch) * Math.Max(dot, 0.84 * drag)
                            * dab.Strength * dab.DepositionScale * dab.FlowScale * brush.Flow * Math.Min(1, load);
                    }
                }
                if (tipCoverage <= 1e-6 && glaze <= 1e-8)
                {
                    continue;
                }

                double bristleContact = 1;
                if (material.Texture > 1e-9)
                {
                    double acrossScale = Math.Max(0.08, dab.MajorRadius * material.BristleScale);
                    double alongScale = Math.Max(2, dab.MajorRadius * 8);
                    double bristle = ToUnit(Fbm(
                        bristleNoise,
                        brushX / acrossScale,
                        dab.Distance / alongScale,
                        material.NoiseOctaves));
                    double streak = 0.22 + (0.78 * SmoothStep(0.2, 0.78, bristle));
                    bristleContact = Lerp(1, streak, material.Texture);
                }

                double paperContact = 1;
                if (grain > 1e-9)
                {
                    double paper = ToUnit(Fbm(
                        paperNoise,
                        documentX / material.GrainScale,
                        documentY / material.GrainScale,
                        material.NoiseOctaves));
                    if (stretchMix > 0)
                    {
                        double dragged = ToUnit(Fbm(bristleNoise, pathAcross / material.GrainScale,
                            pathAlong / (material.GrainScale * stretch), material.NoiseOctaves));
                        paper = Lerp(paper, dragged, stretchMix);
                    }
                    double caught = SmoothStep(paperThreshold - 0.14, paperThreshold + 0.14, paper);
                    paperContact = Lerp(1, caught, grain);
                    // Graphite leaves a thin gray film between the grains that catch the point.
                    paperContact = Lerp(paperContact, 0.23 + 0.77 * paperContact, material.PressureGrain);
                }

                double contact = tipCoverage * bristleContact * paperContact;
                double paintAmount = brush.Flow * dab.FlowScale * Math.Min(1, load);
                if (bristleIndex < 0)
                {
                    contact *= paintAmount;
                    paintAmount = 1;
                }
                else if (!bristleLoads.IsEmpty)
                {
                    paintAmount *= bristleLoads[bristleIndex];
                }
                // For rake bristles, alpha levels shape contact before flow and load set the paint amount.
                double leveledAlpha = SmoothStep(material.AlphaLow, material.AlphaHigh, contact);
                double curvedAlpha = material.AlphaGamma == 1
                    ? leveledAlpha
                    : Math.Pow(Math.Clamp(leveledAlpha, 0, 1), material.AlphaGamma);
                double strengthContact = dab.Strength;
                if (brush.EnableTexture && brush.EffectiveUsePerlinOpacity)
                {
                    // Sample in path coordinates so neighboring dabs share long
                    // bristle lanes instead of averaging away independent noise.
                    double across = (-deltaX * dab.Tangent.Y) + (deltaY * dab.Tangent.X);
                    double along = dab.Distance + (deltaX * dab.Tangent.X) + (deltaY * dab.Tangent.Y);
                    double bristle = ToUnit(Fbm(bristleNoise,
                        across / Math.Max(0.08, dab.MajorRadius * material.BristleScale),
                        along / Math.Max(2, dab.MajorRadius * 8), material.NoiseOctaves));
                    double streak = SmoothStep(0.3, 0.7, bristle);
                    strengthContact *= Lerp(0.03, 1, streak * streak);
                }

                double deposit = curvedAlpha * pigmentDepth * paintAmount * alphaModulation * dab.DepositionScale * strengthContact;
                if (glaze > 0)
                    deposit = dab.Mode == StrokeDabMode.Legacy ? deposit + glaze
                        : 1 - (1 - Math.Min(1, deposit)) * (1 - Math.Min(1, glaze));
                if (deposit <= 1e-8)
                {
                    continue;
                }

                int pixelIndex = (localY * layerWidth) + localX;
                AccumulateDeposit(pixelIndex, deposit, dab, opticalDepth, colorRed, colorGreen, colorBlue, colorAlpha);
            }
        }
    }

    private static double Speck(double x, double y, int seed, bool dragged = false)
    {
        int column = (int)Math.Floor(x), row = (int)Math.Floor(y);
        double dx = x - column - 0.5 - 0.26 * SignedHash(seed, column, row, 0x412DC763u);
        double dy = y - row - 0.5 - 0.26 * SignedHash(seed, column, row, 0xA733859Bu);
        double radius = 0.145 + 0.11 * SignedHash(seed, column, row, 0x964E01D3u);
        if (dragged)
        {
            // Ink dragged from the dot thins into a soft tail on its trailing side.
            double fade = dy < 0 ? 0.56 : 1;
            double distance = dx * dx + dy * dy * fade * fade;
            return (1 - SmoothStep(radius * radius * 0.18, radius * radius * 1.9, distance))
                * (dy < 0 ? 0.71 : 1);
        }
        return 1 - SmoothStep(radius * radius * 0.65, radius * radius * 1.5, dx * dx + dy * dy);
    }

    private static bool IsCleanRoundBrush(ParametricBrushDefinition brush) =>
        brush.SampledTip is null
        && brush.Shape == ParametricBrushShape.Round
        && !(brush.EnableTexture && brush.EffectiveUsePerlinOpacity)
        && brush.Material.DirectionalOverlay <= 1e-9
        && brush.Material.EdgeSpeckles <= 1e-9
        && brush.Material.SoftGrainOverlay <= 1e-9
        && brush.Material.Texture <= 1e-9
        && brush.Material.Grain <= 1e-9
        && brush.Material.EdgeRoughness <= 1e-9
        && brush.Material.AlphaVariation <= 1e-9;

    private static void DepositCleanRoundDab(
        Dab dab,
        DabPixelBounds workBounds,
        ParametricBrushDefinition brush,
        int layerLeft,
        int layerTop,
        int layerWidth,
        float[] opticalDepth,
        float[]? colorRed,
        float[]? colorGreen,
        float[]? colorBlue,
        float[]? colorAlpha)
    {
        AlphaBrushMaterial material = brush.Material;
        double radius = dab.MajorRadius;
        double radiusSquared = radius * radius;
        double softness = AntialiasWidth + ((1 - material.Hardness) * radius);
        double load = material.PaintLoad * (1 - (material.LoadDecay * dab.Progress));
        double outsideNormalized = 1 + (AntialiasWidth / radius);
        double outsideSquared = outsideNormalized * outsideNormalized;
        double insideNormalized = 1 - (softness / radius);
        double insideSquared = insideNormalized > 0 ? insideNormalized * insideNormalized : -1;
        double pigmentDepth = Math.Max(1, load);
        double contactScale = brush.Flow * dab.FlowScale * Math.Min(1, load);

        for (int localY = workBounds.Top; localY <= workBounds.Bottom; localY++)
        {
            double deltaY = layerTop + localY + 0.5 - dab.Position.Y;
            double deltaYSquared = deltaY * deltaY;
            for (int localX = workBounds.Left; localX <= workBounds.Right; localX++)
            {
                double deltaX = layerLeft + localX + 0.5 - dab.Position.X;
                double normalizedSquared = ((deltaX * deltaX) + deltaYSquared) / radiusSquared;
                if (normalizedSquared >= outsideSquared) continue;

                double tipCoverage;
                if (normalizedSquared <= insideSquared)
                {
                    tipCoverage = 1;
                }
                else
                {
                    double distance = (Math.Sqrt(normalizedSquared) - 1) * radius;
                    tipCoverage = 1 - SmoothStep(-softness, AntialiasWidth, distance);
                    if (tipCoverage <= 1e-6) continue;
                }

                double leveledAlpha = SmoothStep(
                    material.AlphaLow,
                    material.AlphaHigh,
                    tipCoverage * contactScale);
                double curvedAlpha = material.AlphaGamma == 1
                    ? leveledAlpha
                    : Math.Pow(Math.Clamp(leveledAlpha, 0, 1), material.AlphaGamma);
                double deposit = curvedAlpha * pigmentDepth * dab.DepositionScale * dab.Strength;
                if (deposit <= 1e-8) continue;
                int pixelIndex = (localY * layerWidth) + localX;
                AccumulateDeposit(pixelIndex, deposit, dab, opticalDepth, colorRed, colorGreen, colorBlue, colorAlpha);
            }
        }
    }

    private static DabPixelBounds GetPixelBounds(
        Dab dab,
        ParametricBrushDefinition brush,
        int layerLeft,
        int layerTop,
        int layerWidth,
        int layerHeight)
    {
        double extent = GetBoundingRadius(dab, brush) * (1 + brush.Material.EdgeRoughness) + 2;
        return new DabPixelBounds(
            Math.Max(0, (int)Math.Floor(dab.Position.X - extent) - layerLeft),
            Math.Max(0, (int)Math.Floor(dab.Position.Y - extent) - layerTop),
            Math.Min(layerWidth - 1, (int)Math.Ceiling(dab.Position.X + extent) - layerLeft),
            Math.Min(layerHeight - 1, (int)Math.Ceiling(dab.Position.Y + extent) - layerTop));
    }

    private static double EvaluateSdf(double x, double y, Dab dab, ParametricBrushDefinition brush,
        double tipRadius, out int bristleIndex)
    {
        bristleIndex = -1;
        return brush.Shape switch
        {
            ParametricBrushShape.Round => EllipseSdf(x, y, dab.MajorRadius, dab.MajorRadius),
            ParametricBrushShape.Flat => SuperellipseSdf(x, y, dab.MajorRadius, dab.MinorRadius),
            ParametricBrushShape.Chisel => BoxSdf(x, y, dab.MajorRadius, dab.MinorRadius),
            ParametricBrushShape.Rectangle => BoxSdf(x, y, dab.MajorRadius, dab.MinorRadius),
            ParametricBrushShape.Rake => RakeSdf(x, y, dab.MajorRadius, tipRadius, brush.RakeCount, out bristleIndex),
            _ => throw new ArgumentOutOfRangeException(nameof(brush))
        };
    }

    private static double GetBoundingRadius(Dab dab, ParametricBrushDefinition brush) =>
        brush.SampledTip is not null || brush.Shape is ParametricBrushShape.Rectangle or ParametricBrushShape.Chisel
            ? Math.Sqrt((dab.MajorRadius * dab.MajorRadius) + (dab.MinorRadius * dab.MinorRadius))
            : dab.MajorRadius;

    private static double EvaluateSampledCoverage(
        double x,
        double y,
        Dab dab,
        SampledBrushTip tip)
    {
        double normalizedX = (x / Math.Max(1e-9, dab.MajorRadius * 2)) + 0.5;
        double normalizedY = (y / Math.Max(1e-9, dab.MinorRadius * 2)) + 0.5;
        if (normalizedX < 0 || normalizedX > 1 || normalizedY < 0 || normalizedY > 1)
        {
            return 0;
        }
        return tip.SampleNormalizedCoverage(normalizedX, normalizedY);
    }

    private static double EllipseSdf(double x, double y, double radiusX, double radiusY)
    {
        double normalized = Math.Sqrt(((x * x) / (radiusX * radiusX)) + ((y * y) / (radiusY * radiusY)));
        return (normalized - 1) * Math.Min(radiusX, radiusY);
    }

    private static double SuperellipseSdf(double x, double y, double radiusX, double radiusY)
    {
        double normalized = Math.Pow(
            Math.Pow(Math.Abs(x / radiusX), 4) + Math.Pow(Math.Abs(y / radiusY), 4),
            0.25);
        return (normalized - 1) * Math.Min(radiusX, radiusY);
    }

    private static double BoxSdf(double x, double y, double halfWidth, double halfHeight)
    {
        double deltaX = Math.Abs(x) - halfWidth;
        double deltaY = Math.Abs(y) - halfHeight;
        double outside = Math.Sqrt((Math.Max(deltaX, 0) * Math.Max(deltaX, 0))
            + (Math.Max(deltaY, 0) * Math.Max(deltaY, 0)));
        return outside + Math.Min(Math.Max(deltaX, deltaY), 0);
    }

    private static double GetRakeBristleRadius(double majorRadius, double minorRadius, int count) =>
        Math.Max(0.04, Math.Min(minorRadius, majorRadius / (count * 1.45)));

    private static double RakeSdf(double x, double y, double majorRadius, double bristleRadius,
        int count, out int bristleIndex)
    {
        double span = majorRadius * 1.7;
        double spacing = span / (count - 1);
        bristleIndex = Math.Clamp((int)Math.Round((x + span * 0.5) / spacing), 0, count - 1);
        double offset = x + span * 0.5 - bristleIndex * spacing;
        return Math.Sqrt(offset * offset + y * y) - bristleRadius;
    }

    private static void AccumulateDeposit(int index, double deposit, Dab dab, float[] depth,
        float[]? red, float[]? green, float[]? blue, float[]? alpha)
    {
        if (dab.Mode == StrokeDabMode.Uniform)
        {
            float coverage = (float)Math.Min(1, deposit);
            if (coverage <= depth[index]) return;
            depth[index] = coverage;
            if (red is not null)
            {
                red[index] = coverage * dab.Color.R / 255f;
                green![index] = coverage * dab.Color.G / 255f;
                blue![index] = coverage * dab.Color.B / 255f;
                alpha![index] = coverage * dab.Color.A / 255f;
            }
            return;
        }
        if (dab.Mode == StrokeDabMode.BuildUp)
            deposit = -Math.Log(Math.Max(1e-8, 1 - deposit));
        if (red is null) depth[index] = (float)Math.Min(20, depth[index] + deposit);
        else AddColorDeposit(index, deposit, dab.Color, depth, red, green!, blue!, alpha!);
    }

    private static byte[] ResolvePixels(
        float[] opticalDepth,
        float[]? colorRed,
        float[]? colorGreen,
        float[]? colorBlue,
        float[]? colorAlpha,
        Color color,
        bool uniformCoverage,
        int maximumWorkers,
        CancellationToken cancellationToken)
    {
        byte[] pixels = new byte[checked(opticalDepth.Length * 4)];
        double sourceAlpha = color.A / 255d;
        int rangeCount = opticalDepth.Length >= MinimumParallelResolvePixels
            ? Math.Min(maximumWorkers, Math.Max(1, opticalDepth.Length / MinimumParallelResolvePixels))
            : 1;
        if (rangeCount == 1)
        {
            ResolveRange(0, opticalDepth.Length);
        }
        else
        {
            Parallel.For(0, rangeCount,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = rangeCount },
                range =>
                {
                    int start = (int)((long)opticalDepth.Length * range / rangeCount);
                    int end = (int)((long)opticalDepth.Length * (range + 1) / rangeCount);
                    ResolveRange(start, end);
                });
        }

        return pixels;
        void ResolveRange(int start, int end)
        {
            for (int index = start; index < end; index++)
            {
                if ((index & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                float depth = opticalDepth[index];
                if (depth <= 0) continue;
                int offset = index * 4;
                double coverage = uniformCoverage ? depth : 1 - Math.Exp(-depth);
                if (colorRed is null || colorGreen is null || colorBlue is null || colorAlpha is null)
                {
                    double alpha = coverage * sourceAlpha;
                    pixels[offset] = ToByte(color.B * alpha);
                    pixels[offset + 1] = ToByte(color.G * alpha);
                    pixels[offset + 2] = ToByte(color.R * alpha);
                    pixels[offset + 3] = ToByte(255 * alpha);
                    continue;
                }

                double inverse = 1d / depth;
                double pixelAlpha = coverage * (colorAlpha[index] * inverse);
                pixels[offset] = ToByte(colorBlue[index] * inverse * pixelAlpha * 255);
                pixels[offset + 1] = ToByte(colorGreen[index] * inverse * pixelAlpha * 255);
                pixels[offset + 2] = ToByte(colorRed[index] * inverse * pixelAlpha * 255);
                pixels[offset + 3] = ToByte(255 * pixelAlpha);
            }
        }
    }

    private static void AddColorDeposit(
        int pixelIndex,
        double deposit,
        Color color,
        float[] opticalDepth,
        float[] colorRed,
        float[] colorGreen,
        float[] colorBlue,
        float[] colorAlpha)
    {
        float current = opticalDepth[pixelIndex];
        float updated = (float)Math.Min(20, current + deposit);
        float applied = updated - current;
        opticalDepth[pixelIndex] = updated;
        colorRed[pixelIndex] += applied * (color.R / 255f);
        colorGreen[pixelIndex] += applied * (color.G / 255f);
        colorBlue[pixelIndex] += applied * (color.B / 255f);
        colorAlpha[pixelIndex] += applied * (color.A / 255f);
    }

    private static Color ResolveDabColor(RegionBrushStroke stroke, double progress)
    {
        if (stroke.ColorRamp is not { } ramp || ramp.Colors.Count == 0)
        {
            return stroke.PaintColor;
        }
        return InterpolateRamp(ramp, progress);
    }

    private static Color InterpolateRamp(StrokeColorRamp ramp, double progress)
    {
        IReadOnlyList<double> positions = ramp.Progress;
        IReadOnlyList<Color> colors = ramp.Colors;
        if (positions.Count != colors.Count || positions.Count == 0)
        {
            return colors.Count > 0 ? colors[0] : Colors.Transparent;
        }
        if (progress <= positions[0])
        {
            return colors[0];
        }
        if (progress >= positions[^1])
        {
            return colors[^1];
        }
        int high = 1;
        while (high < positions.Count && positions[high] < progress)
        {
            high++;
        }
        int low = high - 1;
        double span = positions[high] - positions[low];
        double amount = span <= 1e-9 ? 0 : (progress - positions[low]) / span;
        return colors[low] + (colors[high] - colors[low]) * (float)amount;
    }

    private static double Fbm(SeededPerlinNoise noise, double x, double y, int octaves)
    {
        double sum = 0;
        double weight = 0;
        double amplitude = 1;
        double frequency = 1;
        for (int octave = 0; octave < octaves; octave++)
        {
            sum += noise.Sample(x * frequency, y * frequency) * amplitude;
            weight += amplitude;
            amplitude *= 0.5;
            frequency *= 2;
        }

        return weight <= 1e-12 ? 0 : Math.Clamp(sum / weight, -1, 1);
    }

    private static double GetBrushAngle(Vector tangent, ParametricBrushDefinition brush)
    {
        double fixedAngle = brush.AngleDegrees * Math.PI / 180;
        double pathNormalAngle = Math.Atan2(tangent.Y, tangent.X) + (Math.PI * 0.5) + fixedAngle;
        return fixedAngle + (ShortestAngle(pathNormalAngle - fixedAngle) * brush.FollowDirection);
    }

    private static double ShortestAngle(double angle)
    {
        while (angle > Math.PI)
        {
            angle -= Math.Tau;
        }

        while (angle < -Math.PI)
        {
            angle += Math.Tau;
        }

        return angle;
    }

    private static double SmoothStep(double edge0, double edge1, double value)
    {
        double width = Math.Max(1e-9, edge1 - edge0);
        double amount = Math.Clamp((value - edge0) / width, 0, 1);
        return amount * amount * (3 - (2 * amount));
    }

    private static double ToUnit(double value) => Math.Clamp((value * 0.5) + 0.5, 0, 1);

    private static double DegreesToRadians(double value) => value * Math.PI / 180;

    internal static double SignedHash(int seed, int strokeId, int dabIndex, uint channel)
    {
        unchecked
        {
            uint value = (uint)seed ^ ((uint)strokeId * 0x9E3779B9u) ^ ((uint)dabIndex * 0x85EBCA6Bu) ^ channel;
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return (value / (double)uint.MaxValue * 2) - 1;
        }
    }

    private static byte ToByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private static double Lerp(double first, double second, double amount) => first + ((second - first) * amount);

    internal readonly record struct Dab(
        int TipIndex, Point Position, Point PathPosition, double NominalDiameter, double ContactPressure, double SpeedEffect,
        double Angle,
        double MajorRadius,
        double MinorRadius,
        double Distance,
        double Progress,
        double DepositionScale,
        double Strength,
        Vector Tangent,
        Color Color,
        StrokeDabMode Mode,
        double FlowScale);

    private readonly record struct DabPixelBounds(int Left, int Top, int Right, int Bottom)
    {
        internal bool IsEmpty => Right < Left || Bottom < Top;
        internal int Width => IsEmpty ? 0 : Right - Left + 1;
        internal int Height => IsEmpty ? 0 : Bottom - Top + 1;

        internal DabPixelBounds Intersect(DabPixelBounds other) => new(
            Math.Max(Left, other.Left),
            Math.Max(Top, other.Top),
            Math.Min(Right, other.Right),
            Math.Min(Bottom, other.Bottom));
    }

}
