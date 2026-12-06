using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TracerLab.Imaging.Brushes;

namespace TracerLab.Imaging.Regions;

public sealed record RegionBrushStroke(
    int Id,
    IReadOnlyList<int> SourceChainIds,
    IReadOnlyList<Point> Centerline,
    IReadOnlyList<double> CumulativeDistances,
    IReadOnlyList<double> BaseDiameters,
    IReadOnlyList<double> Diameters,
    double Length,
    Color SampledColor,
    Color Color,
    StreamGeometry Geometry)
{
    /// <summary>The unmodified paint color. Vector compatibility uses <see cref="Color"/>, whose alpha includes flow.</summary>
    public Color PaintColor { get; init; } = Color;

    

    /// <summary>A disposable render cache regenerated from the stroke and brush definition.</summary>
    public RegionBrushStrokeRaster? AlphaRaster { get; init; }

    /// <summary>Optional per-position paint colors used by the alpha raster renderer.</summary>
    public StrokeColorRamp? ColorRamp { get; init; }

    internal FreeDrawingBrushDynamics? FreeDrawingDynamics { get; init; }

    internal bool ApplyStrokePressure { get; init; }
    internal StrokePenInput? PenInput { get; init; }
}

public sealed record RegionBrushStrokeRaster(BitmapSource Bitmap, Rect DocumentBounds);

/// <summary>Per-position paint colors sampled along the original stroke path.</summary>
public sealed record StrokeColorRamp(IReadOnlyList<double> Progress, IReadOnlyList<Color> Colors);


