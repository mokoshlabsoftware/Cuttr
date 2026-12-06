using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TracerLab.Imaging.Regions;

namespace TracerLab.Imaging.Brushes;

public sealed record StampPath(string Data, double Opacity);

public sealed record VectorStamp(int Width, int Height, StampPath[] Paths)
{
    public void Validate()
    {
        if (Width is < 1 or > SampledBrushTip.MaximumDimension || Height is < 1 or > SampledBrushTip.MaximumDimension
            || Paths is null || Paths.Any(p => p is null || string.IsNullOrWhiteSpace(p.Data) || !(p.Opacity >= 0 && p.Opacity <= 1)))
            throw new ArgumentException("Invalid vector stamp.");
    }

    public SampledBrushTip Rasterize(string name, bool retainVector)
    {
        Validate();
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            foreach (var path in Paths)
            {
                dc.PushOpacity(path.Opacity);
                dc.DrawGeometry(System.Windows.Media.Brushes.Black, null, Geometry.Parse(path.Data));
                dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        byte[] pixels = new byte[Width * Height * 4], coverage = new byte[Width * Height];
        bitmap.CopyPixels(pixels, Width * 4, 0);
        for (int i = 0; i < coverage.Length; i++) coverage[i] = pixels[i * 4 + 3];
        return new SampledBrushTip { Width = Width, Height = Height, SourceName = name, Coverage = coverage,
            VectorSource = retainVector ? this : null }.WithComputedHash();
    }

    public static VectorStamp FromShape(ParametricBrushDefinition brush)
    {
        const int side = 128;
        Geometry shape;
        Rect bounds = new(0, 0, side, side);
        if (brush.Shape == ParametricBrushShape.Rake)
        {
            GeometryGroup rake = new();
            double radius = Math.Min(side * brush.AspectRatio * 0.5, side / (2.9 * brush.RakeCount));
            for (int j = 0; j < brush.RakeCount; j++)
                rake.Children.Add(new EllipseGeometry(new Point(side * (0.075 + 0.85 * j / (brush.RakeCount - 1d)), side * 0.5), radius, radius / brush.AspectRatio));
            shape = rake;
        }
        else if (brush.Shape == ParametricBrushShape.Flat)
            shape = Geometry.Parse("M64,0 C119,0 128,9 128,64 C128,119 119,128 64,128 C9,128 0,119 0,64 C0,9 9,0 64,0 Z");
        else shape = brush.Shape == ParametricBrushShape.Round ? new EllipseGeometry(bounds) : new RectangleGeometry(bounds);
        return new(side, side, [new(PathGeometry.CreateFromGeometry(shape).ToString(CultureInfo.InvariantCulture), 1)]);
    }
}
