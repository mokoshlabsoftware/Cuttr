using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App;
using Cuttr.App.Controls;

// Run from the repository root: dotnet run --project tests/SelectionRendering -c Release
static class Program
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly string Output = Path.Combine(App.Artifacts, "selection-rendering");
    static readonly MethodInfo Draw = typeof(ImageCanvas).GetMethod("DrawSelectionOutlines", Private)!;
    static readonly MethodInfo Hit = typeof(ImageCanvas).GetMethod("HitImage", Private)!;
    static readonly MethodInfo Wait = typeof(ImageCanvas).GetMethod("WaitForImagesAsync", Private)!;
    static readonly FieldInfo Mask = typeof(ImageCanvas).GetField("selectionOutlineMask", Private)!;
    static readonly FieldInfo Phase = typeof(ImageCanvas).GetField("selectionTextureOffset", Private)!;
    static int checks;

    [STAThread] static void Main()
    {
        var app = new Application();
        foreach (var key in new[] { "WindowBrush", "CheckerA", "CheckerB", "BorderBrush" }) app.Resources[key] = Brushes.Black;
        app.Resources["TextBrush"] = Brushes.White;
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Run(); Console.WriteLine($"PASS: {checks} selection rendering checks"); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        });
        Environment.ExitCode = app.Run();
    }

    static async Task Run()
    {
        Directory.CreateDirectory(Output);
        const int size = 256;
        var pixels = new byte[size * size * 4];
        // A staircase silhouette, rectangular hole and detached single-pixel island.
        for (int y = 16; y < 240; y++) for (int x = 16; x < 240 - y / 2; x++)
            if (!(x >= 48 && x < 80 && y >= 64 && y < 96))
                Array.Fill<byte>(pixels, 255, (y * size + x) * 4, 4);
        Array.Fill<byte>(pixels, 255, (220 * size + 240) * 4, 4);
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var path = Path.Combine(Output, "fixture.png");
        Save(source, path);
        var canvas = new ImageCanvas();
        canvas.Measure(new Size(640, 480)); canvas.Arrange(new Rect(0, 0, 640, 480));
        canvas.SetImages([], size, size, selected: [new(path, new Rect(0, 0, size, size))], animateSelection: false);
        await Ready(canvas);

        foreach (double dpi in new[] { 1d, 1.25, 1.5, 2d })
        {
            VisualTreeHelper.SetRootDpi(canvas, new DpiScale(dpi, dpi));
            foreach (double zoom in new[] { .005, .14, .5, 1, 2, 8, 32 })
            {
                canvas.Fit(); canvas.ActualSize(); canvas.ZoomBy(zoom);
                // Keep the top-left corner visible while most of the contour goes offscreen.
                canvas.PanBy((128 - 16) * zoom - 80, (128 - 16) * zoom - 60);
                await Ready(canvas);
                var first = Render(canvas, dpi);
                var mask = (BitmapSource)Mask.GetValue(canvas)!;
                var coverage = Coverage(canvas, dpi);
                Check(mask.PixelWidth <= (int)(640 * dpi) && mask.PixelHeight <= (int)(480 * dpi), "Mask allocation is bounded by viewport");
                Check(Enumerable.Range(0, coverage.Length / 4).Any(i => coverage[i * 4 + 3] == 255), "Outline remains visible");
                Check(Enumerable.Range(0, first.Length / 4).All(i => first[i * 4 + 3] == coverage[i * 4 + 3]), "Textured frame exactly covers the outline with no gaps or stray pixels");
                Phase.SetValue(canvas, ((int)Phase.GetValue(canvas)! + 1) % 16);
                var second = Render(canvas, dpi);
                Check(!first.SequenceEqual(second), "Marching ants change pixels at every zoom and DPI");
                Check(ReferenceEquals(mask, Mask.GetValue(canvas)), "Animation reuses the raster mask");
                if (zoom >= 1)
                {
                    // Independent geometric checks on known horizontal and vertical edges.
                    int cx = (int)(240 * dpi), cy = (int)(180 * dpi);
                    for (int offset = 4; offset < 12; offset++)
                    {
                        Check(Alpha(coverage, (int)(640 * dpi), cx + offset, cy) == 255, "Horizontal edge is continuous");
                        Check(Alpha(coverage, (int)(640 * dpi), cx, cy + offset) == 255, "Vertical edge is continuous");
                        Check(Alpha(coverage, (int)(640 * dpi), cx + offset, cy + 2) == 0, "Outline stays one device pixel wide");
                    }
                }
            }
        }

        VisualTreeHelper.SetRootDpi(canvas, new DpiScale(1, 1));
        canvas.Fit(); canvas.ActualSize(); await Ready(canvas); Render(canvas, 1);
        var exact = (BitmapSource)Mask.GetValue(canvas)!;
        var bytes = Coverage(canvas, 1);
        Check(Alpha(bytes, 640, 240, 176) == 255, "Hole boundary is retained");
        Check(Alpha(bytes, 640, 252, 188) == 0, "Hole interior has no diagonal streaks");
        Check(Alpha(bytes, 640, 432, 332) == 255, "Detached single-pixel island is retained");
        var oldMask = Mask.GetValue(canvas);
        canvas.PanBy(.75, .25); await Ready(canvas); Render(canvas, 1);
        Check(!ReferenceEquals(oldMask, Mask.GetValue(canvas)), "Fractional pan refreshes the mask");
        canvas.SetImages([], size, size); await Ready(canvas);
        Check(Render(canvas, 1).All(b => b == 0), "Clearing selection removes every outline pixel");

        const int hitSize=8;
        var bottomPixels=new byte[hitSize*hitSize*4];
        for(int i=0;i<bottomPixels.Length;i+=4)bottomPixels[i+3]=255;
        var topPixels=new byte[hitSize*hitSize*4];
        topPixels[(5*hitSize+5)*4+3]=255;
        var bottomPath=Path.Combine(Output,"hit-bottom.png");
        var topPath=Path.Combine(Output,"hit-top.png");
        Save(BitmapSource.Create(hitSize,hitSize,96,96,PixelFormats.Bgra32,null,bottomPixels,hitSize*4),bottomPath);
        Save(BitmapSource.Create(hitSize,hitSize,96,96,PixelFormats.Bgra32,null,topPixels,hitSize*4),topPath);
        canvas.SetImages([
            new(bottomPath,new Rect(0,0,hitSize,hitSize),Id:"bottom"),
            new(topPath,new Rect(0,0,hitSize,hitSize),Id:"top")],hitSize,hitSize,fit:true);
        await Ready(canvas);canvas.ActualSize();
        string? HitAt(double x,double y)=>(string?)Hit.Invoke(canvas,[new Point(320-hitSize/2d+x,240-hitSize/2d+y)]);
        Check(HitAt(1.5,1.5)=="bottom","Transparent top-layer pixels click through to the visible output below");
        Check(HitAt(5.5,5.5)=="top","The topmost visible output pixel wins canvas hit testing");
        Check(HitAt(9,9)==null,"Canvas hit testing ignores empty space");

        // Optional complex real asset used by the prior screenshot audit.
        var complex = Path.Combine(App.Artifacts, "selection-audit", "schoolUniform.png");
        if (File.Exists(complex))
        {
            var image = ImageCanvas.LoadBitmap(complex);
            canvas.SetImages([], image.PixelWidth, image.PixelHeight, selected: [new(complex, new Rect(0, 0, image.PixelWidth, image.PixelHeight))]);
            await Ready(canvas); canvas.Fit(); await Ready(canvas);
            Render(canvas, 1, Path.Combine(Output, "complex-fit.png"));
            var build = typeof(ImageCanvas).GetMethod("BuildContour", BindingFlags.Static | BindingFlags.NonPublic)!;
            var geometry = (StreamGeometry)build.Invoke(null, [image, false, 0])!;
            var figures = PathGeometry.CreateFromGeometry(geometry).Figures;
            var anchor = figures[0].StartPoint;
            foreach (double zoom in new[] { .5, 2, 8, 32 })
            {
                canvas.Fit(); canvas.ActualSize(); canvas.ZoomBy(zoom);
                canvas.PanBy((image.PixelWidth / 2d - anchor.X) * zoom, (image.PixelHeight / 2d - anchor.Y) * zoom);
                await Ready(canvas);
                var actual = Render(canvas, 1, Path.Combine(Output, $"complex-zoom-{zoom}.png"));
                // Independent WPF line rendering creates a tolerance band around
                // every valid edge; any remote diagonal would fall outside it.
                var reference = new DrawingVisual();
                Point View(Point point) => new(320 + (point.X - anchor.X) * zoom, 240 + (point.Y - anchor.Y) * zoom);
                using (var dc = reference.RenderOpen()) foreach (var figure in figures)
                {
                    var start = figure.StartPoint;
                    foreach (var segment in figure.Segments)
                    {
                        IEnumerable<Point> points = segment is LineSegment line ? [line.Point] : ((PolyLineSegment)segment).Points;
                        foreach (var end in points)
                        { dc.DrawLine(new Pen(Brushes.White, 4) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square }, View(start), View(end)); start = end; }
                    }
                }
                var surface = new RenderTargetBitmap(640, 480, 96, 96, PixelFormats.Pbgra32); surface.Render(reference);
                var expected = Bytes(surface);
                Check(Enumerable.Range(0, actual.Length / 4).Any(i => actual[i * 4 + 3] > 0), "Complex offscreen contour remains visible");
                Check(Enumerable.Range(0, actual.Length / 4).All(i => actual[i * 4 + 3] == 0 || expected[i * 4 + 3] > 0), "Complex contour has no remote streaks through maximum zoom");
            }
        }
    }

    static async Task Ready(ImageCanvas canvas)
    { await (Task)Wait.Invoke(canvas, null)!; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
    static byte[] Render(ImageCanvas canvas, double dpi, string? path = null)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw.Invoke(canvas, [dc]);
        var surface = new RenderTargetBitmap((int)(640 * dpi), (int)(480 * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
        surface.Render(visual);
        if (path != null) Save(surface, path);
        return Bytes(surface);
    }
    static byte[] Coverage(ImageCanvas canvas, double dpi)
    {
        var bitmap = (BitmapSource)Mask.GetValue(canvas)!;
        var bounds = (Int32Rect)typeof(ImageCanvas).GetField("selectionOutlinePixels", Private)!.GetValue(canvas)!;
        int width = (int)(640 * dpi), height = (int)(480 * dpi);
        var result = new byte[width * height * 4];
        var source = Bytes(bitmap);
        for (int y = 0; y < bounds.Height; y++)
            Array.Copy(source, y * bounds.Width * 4, result, ((bounds.Y + y) * width + bounds.X) * 4, bounds.Width * 4);
        return result;
    }
    static byte[] Bytes(BitmapSource bitmap)
    { var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0); return bytes; }
    static byte Alpha(byte[] pixels, int width, int x, int y) => pixels[(y * width + x) * 4 + 3];
    static void Save(BitmapSource bitmap, string path)
    { var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); png.Save(file); }
    static void Check(bool valid, string label)
    { if (!valid) throw new InvalidOperationException(label); checks++; }
}
