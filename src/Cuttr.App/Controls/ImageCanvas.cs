using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Geometry;
using Cuttr.App.Viewport;

namespace Cuttr.App.Controls;

public record ImageItem(string Path, Rect Bounds, double Opacity = 1, string? Id = null);
public record SelectionItem(string Path, Rect Bounds, bool UseLuminance = false);

public sealed partial class ImageCanvas : FrameworkElement
{
    internal bool HideLayerGuides { get; set; }
    // ViewportState is copied from TracerLab.Core, including cursor-anchored zoom.
    private readonly ViewportState viewport = new(.005, 32);
    private readonly Dictionary<string, BitmapImage> images = [];
    private readonly Dictionary<(string Path, bool UseLuminance), SelectionEdge[]> selectionContours = [];
    private readonly Dictionary<(string Path, bool UseLuminance), int> selectionContourLevels = [];
    private BitmapSource? selectionOutlineMask;
    private Int32Rect selectionOutlinePixels;
    private readonly record struct SelectionEdge(int X1, int Y1, int X2, int Y2);
    private readonly DrawingVisual selectionVisual = new(), regionVisual = new();
    private DrawingGroup? imageDrawing;
    private DrawingBrush? checkerBrush;
    private Task imagePreparation = Task.CompletedTask, contourPreparation = Task.CompletedTask;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<(bool Luminance, int Level), SelectionEdge[]>> contourCache = new();
    private static readonly SemaphoreSlim contourWorkers = new(2);
    private long imageRevision;
    private long contourRevision;
    private int[] requestedContourLevels = [];
    private Window? ownerWindow;
    public event Action<Exception>? ImageLoadFailed;
    private List<ImageItem> items = [];
    private List<SelectionItem> selections = [];
    private readonly DispatcherTimer selectionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer busyTimer = new() { Interval = TimeSpan.FromMilliseconds(66) };
    private readonly BitmapImage selectionTexture = new(new Uri("pack://application:,,,/Cuttr.App;component/Assets/SelectionOutline.png"));
    private BitmapSource? tintedSelectionTexture;
    private int selectionTextureOffset;
    private bool animateSelection = true;
    private bool busy;
    private ImageBrush? busyNoise;
    private Brush? lightTileMask;
    private double noiseOffsetX, noiseOffsetY;
    private Size documentSize;
    private Point? panStart;
    private Point? clickStart;
    private bool panMoved;
    private bool pendingFit=true;
    public double Zoom => viewport.Zoom;
    internal void ZoomBy(System.Windows.Point viewAnchor, double factor)
    {
        viewport.ZoomBy(new(viewAnchor.X, viewAnchor.Y), factor);
        selectionOutlineMask=null;QueueSelectionContours();InvalidateVisual();ViewChanged?.Invoke();
    }
    public PointD ViewCenter => viewport.Center;
    internal int SelectionOutlineCount => selections.Count;
    internal IReadOnlyList<ImageItem> DisplayedItems => items;
    public event Action? ViewChanged;
    public event Action<string>? ImageClicked;
    public ImageCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        AddVisualChild(selectionVisual); AddVisualChild(regionVisual);
        SizeChanged += (_, _) => { viewport.Resize(ActualWidth, ActualHeight); selectionOutlineMask=null;if(pendingFit)Fit();QueueSelectionContours();InvalidateVisual(); };
        selectionTexture.Freeze();
        selectionTimer.Tick += (_, _) => { selectionTextureOffset = (selectionTextureOffset + 1) % selectionTexture.PixelWidth; DrawSelectionVisual(); };
        busyTimer.Tick += (_, _) =>
        {
            // A slow diagonal drift keeps the processing shimmer calm.
            noiseOffsetX = (noiseOffsetX + 4.48) % NoiseTile;
            noiseOffsetY = (noiseOffsetY + 2.4) % NoiseTile;
            if (busyNoise != null) busyNoise.Viewport = new(noiseOffsetX, noiseOffsetY, NoiseTile, NoiseTile);
        };
        Loaded += (_, _) =>
        {
            ownerWindow = Window.GetWindow(this);
            if (ownerWindow != null) ownerWindow.StateChanged += OwnerStateChanged;
            UpdateSelectionTimer(); UpdateBusyTimer(); Appearance.Changed += RefreshColors; RefreshColors();
        };
        IsVisibleChanged += (_, _) => { UpdateSelectionTimer(); UpdateBusyTimer(); };
        Unloaded += (_, _) =>
        {
            selectionTimer.Stop(); busyTimer.Stop(); Appearance.Changed -= RefreshColors;
            if (ownerWindow != null) ownerWindow.StateChanged -= OwnerStateChanged;
            ownerWindow = null;
        };
    }
    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index switch { 0 => selectionVisual, 1 => regionVisual, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    private void OwnerStateChanged(object? sender, EventArgs e) { UpdateSelectionTimer(); UpdateBusyTimer(); }
    private void UpdateSelectionTimer() => selectionTimer.IsEnabled = IsLoaded && IsVisible &&
        ownerWindow?.WindowState != WindowState.Minimized && animateSelection && selections.Count > 0;
    private void UpdateBusyTimer() => busyTimer.IsEnabled = IsLoaded && IsVisible &&
        ownerWindow?.WindowState != WindowState.Minimized && busy;
    public bool IsBusy { get => busy; set { if (busy == value) return; busy = value; UpdateBusyTimer(); InvalidateVisual(); } }
    private void RefreshColors() { tintedSelectionTexture = null; checkerBrush = null; lightTileMask = null; InvalidateVisual(); }
    private BitmapSource SelectionTexture()
    {
        if (tintedSelectionTexture != null) return tintedSelectionTexture;
        var source = new FormatConvertedBitmap(selectionTexture, PixelFormats.Bgra32, null, 0);
        int stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight]; source.CopyPixels(pixels, stride, 0);
        var light = ((SolidColorBrush)Brush("TextBrush")).Color;
        var dark = ((SolidColorBrush)Brush("WindowBrush")).Color;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double amount = (pixels[i] + pixels[i+1] + pixels[i+2]) / (3d * 255);
            pixels[i] = (byte)(dark.B + (light.B-dark.B)*amount);
            pixels[i+1] = (byte)(dark.G + (light.G-dark.G)*amount);
            pixels[i+2] = (byte)(dark.R + (light.R-dark.R)*amount);
        }
        tintedSelectionTexture = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        tintedSelectionTexture.Freeze(); return tintedSelectionTexture;
    }
    private const int NoiseSize = 256;
    private const double NoiseTile = 2560;
    private static BitmapSource? noiseTexture;
    private static BitmapSource NoiseTexture()
    {
        if (noiseTexture != null) return noiseTexture;
        // Tileable multi-octave value noise: white with alpha capped at 15%.
        var pixels = new byte[NoiseSize * NoiseSize * 4];
        for (int y = 0; y < NoiseSize; y++)
            for (int x = 0; x < NoiseSize; x++)
            {
                double value = 0, amplitude = .55, total = 0;
                for (int cells = 8; cells <= 64; cells *= 2, amplitude *= .5)
                { value += amplitude * LatticeNoise(x * cells / (double)NoiseSize, y * cells / (double)NoiseSize, cells); total += amplitude; }
                // Raw noise clusters around the mean; stretch it around the
                // midpoint so dark gaps and bright peaks read as a mosaic.
                value = Math.Clamp((value / total - .5) * 2.6 + .5, 0, 1);
                var alpha = (byte)(value * .15 * 255);
                int i = (y * NoiseSize + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 255; pixels[i + 3] = alpha;
            }
        noiseTexture = BitmapSource.Create(NoiseSize, NoiseSize, 96, 96, PixelFormats.Bgra32, null, pixels, NoiseSize * 4);
        noiseTexture.Freeze(); return noiseTexture;
    }
    private static double LatticeNoise(double x, double y, int cells)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        double Lattice(int ix, int iy)
        {
            uint h = (uint)((ix % cells + cells) % cells) * 374761393u + (uint)((iy % cells + cells) % cells) * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
        }
        double top = Lattice(x0, y0) + (Lattice(x0 + 1, y0) - Lattice(x0, y0)) * fx;
        double bottom = Lattice(x0, y0 + 1) + (Lattice(x0 + 1, y0 + 1) - Lattice(x0, y0 + 1)) * fx;
        return top + (bottom - top) * fy;
    }
    private Brush LightTileMask()
    {
        if (lightTileMask != null) return lightTileMask;
        double Luminance(Color c) => .2126 * c.R + .7152 * c.G + .0722 * c.B;
        bool aIsLight = Luminance(((SolidColorBrush)Brush("CheckerA")).Color) >= Luminance(((SolidColorBrush)Brush("CheckerB")).Color);
        var group = new DrawingGroup();
        using (var tile = group.Open())
        {
            // CheckerA fills the background; the lighter color decides which
            // diagonal half of each tile receives the added light.
            if (aIsLight) { tile.DrawRectangle(Brushes.White, null, new(12, 0, 12, 12)); tile.DrawRectangle(Brushes.White, null, new(0, 12, 12, 12)); }
            else { tile.DrawRectangle(Brushes.White, null, new(0, 0, 12, 12)); tile.DrawRectangle(Brushes.White, null, new(12, 12, 12, 12)); }
        }
        var mask = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
        mask.Freeze(); lightTileMask = mask; return mask;
    }
    private Brush Brush(string key) => (Brush)FindResource(key);
    public void SetImages(IEnumerable<ImageItem> source, int width, int height, bool fit = false, IEnumerable<SelectionItem>? selected = null, bool animateSelection = true)
    {
        var next = source.ToList();
        var nextSelections = selected?.Where(s => !s.Bounds.IsEmpty && s.Bounds.Width > 0 && s.Bounds.Height > 0).ToList() ?? [];
        this.animateSelection = animateSelection; UpdateSelectionTimer();
        if (imagePreparation.IsCompletedSuccessfully && !fit && !pendingFit && documentSize == new Size(width,height) &&
            items.SequenceEqual(next) && selections.SequenceEqual(nextSelections)) return;
        imagePreparation = PrepareImagesAsync(next, nextSelections, width, height, fit, ++imageRevision);
        _ = ObserveImagesAsync(imagePreparation);
    }
    private async Task ObserveImagesAsync(Task preparation)
    {
        try { await preparation; }
        catch (Exception error) { App.LogException(error, "Preparing canvas images"); ImageLoadFailed?.Invoke(error); }
    }
    internal async Task WaitForImagesAsync()
    {
        while(true)
        {
            var current=imagePreparation;await current;
            var contours=contourPreparation;await contours;
            var regionImages=regionPreparation;await regionImages;
            if(current==imagePreparation && contours==contourPreparation && regionImages==regionPreparation)return;
        }
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi,newDpi);
        selectionOutlineMask=null;QueueSelectionContours();InvalidateVisual();
    }
    private async Task PrepareImagesAsync(List<ImageItem> next, List<SelectionItem> nextSelections, int width, int height, bool fit, long revision)
    {
        var paths = next.Select(i => i.Path).Concat(nextSelections.Select(s => s.Path)).Distinct().ToArray();
        var decoded = new BitmapImage[paths.Length];
        // Queue at most one pair from this generation. A superseded 50-layer
        // scene must not leave 50 decodes ahead of the user's latest selection.
        for (int offset=0;offset<paths.Length;offset+=2)
        {
            if (revision != imageRevision) return;
            var batch = paths.Skip(offset).Take(2).Select(path => images.TryGetValue(path,out var image)
                ? Task.FromResult(image) : ImageAssetCache.GetAsync(path)).ToArray();
            var ready = await Task.WhenAll(batch);
            Array.Copy(ready,0,decoded,offset,ready.Length);
        }
        if (revision != imageRevision) return;
        // Commit only once all files decode, keeping the current canvas usable
        // if an image is missing or corrupt.
        bool sceneChanged = !items.SequenceEqual(next);
        items = next;
        selections = nextSelections;
        requestedContourLevels=[];
        selectionOutlineMask=null;
        UpdateSelectionTimer();
        documentSize = new(width, height);
        var used = items.Select(i => i.Path).Concat(selections.Select(s => s.Path)).ToHashSet();
        foreach (var key in images.Keys.Where(k => !used.Contains(k)).ToArray()) images.Remove(key);
        foreach (var key in selectionContours.Keys.Where(k => !used.Contains(k.Path)).ToArray())
        { selectionContours.Remove(key);selectionContourLevels.Remove(key); }
        for (int i = 0; i < paths.Length; i++) images[paths[i]] = decoded[i];
        if (sceneChanged) imageDrawing = null;
        if (fit || pendingFit) Fit();
        QueueSelectionContours();
        InvalidateVisual();
    }
    private int ContourLevel(SelectionItem selection)
    {
        var bitmap=images[selection.Path];var dpi=VisualTreeHelper.GetDpi(this);
        double scale=Math.Max(selection.Bounds.Width*Zoom*dpi.DpiScaleX/bitmap.PixelWidth,
            selection.Bounds.Height*Zoom*dpi.DpiScaleY/bitmap.PixelHeight);
        // Keep exact detail at working zooms. At overview scales a pooled cell
        // is at most one device pixel; avoid the marginal 2x pooling level.
        return scale>=.25?0:Math.Clamp((int)Math.Floor(Math.Log2(1/Math.Max(scale,1e-9))),0,16);
    }
    private void QueueSelectionContours()
    {
        if(selections.Any(s=>!images.ContainsKey(s.Path)))return;
        var levels=selections.Select(ContourLevel).ToArray();
        if(levels.SequenceEqual(requestedContourLevels))return;
        requestedContourLevels=levels;
        contourPreparation=PrepareContoursAsync(selections.ToList(),levels,imageRevision,++contourRevision);
        _=ObserveImagesAsync(contourPreparation);
    }
    private async Task PrepareContoursAsync(List<SelectionItem> selected, int[] levels, long revision, long detailRevision)
    {
        for(int index=0;index<selected.Count;index++)
        {
            var selection=selected[index];var level=levels[index];
            var key = (selection.Path, selection.UseLuminance);
            if (selectionContours.ContainsKey(key) && selectionContourLevels.GetValueOrDefault(key)==level) continue;
            var bitmap = images[selection.Path];
            var cached = contourCache.GetOrCreateValue(bitmap);
            var cacheKey=(selection.UseLuminance,level);
            if (!cached.TryGetValue(cacheKey, out var contour))
            {
                await contourWorkers.WaitAsync();
                try
                {
                    if (revision != imageRevision || detailRevision!=contourRevision) return;
                    if (!cached.TryGetValue(cacheKey, out contour))
                    {
                        contour = await Task.Run(() => BuildContourEdges(bitmap, selection.UseLuminance,level));
                        cached[cacheKey] = contour;
                    }
                }
                finally { contourWorkers.Release(); }
            }
            if (revision != imageRevision || detailRevision!=contourRevision) return;
            selectionContours[key] = contour;
            selectionContourLevels[key]=level;
            selectionOutlineMask=null;
        }
        if (revision == imageRevision && detailRevision==contourRevision) DrawSelectionVisual();
    }
    public static BitmapImage LoadBitmap(string path, int decodeWidth = 0)
    {
        using var timing = UiPerformance.Measure("image decode");
        using var file = File.OpenRead(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
        bitmap.StreamSource = file; bitmap.EndInit(); bitmap.Freeze();
        return bitmap;
    }
    public void Fit()
    {
        pendingFit=ActualWidth<=0 || ActualHeight<=0 || documentSize.Width<=0;
        viewport.Resize(ActualWidth, ActualHeight);
        viewport.Fit(new RectD(0, 0, documentSize.Width, documentSize.Height), 35);
        selectionOutlineMask=null;
        QueueSelectionContours();
        InvalidateVisual(); ViewChanged?.Invoke();
    }
    public void RequestFit()
    {
        pendingFit=true;imageRevision++;
        contourRevision++;requestedContourLevels=[];
        imagePreparation=Task.CompletedTask;contourPreparation=Task.CompletedTask;
        regionRevision++;regionPreparation=Task.CompletedTask;
    }
    public void FitSelection(Rect bounds)
    {
        viewport.Fit(new RectD(bounds.X, bounds.Y, bounds.Width, bounds.Height), 50);
        selectionOutlineMask=null;
        QueueSelectionContours();
        InvalidateVisual(); ViewChanged?.Invoke();
    }
    public void ZoomBy(double factor)
    {
        viewport.ZoomBy(new(ActualWidth / 2, ActualHeight / 2), factor);
        selectionOutlineMask=null;
        QueueSelectionContours();
        InvalidateVisual(); ViewChanged?.Invoke();
    }
    public void ActualSize()
    {
        viewport.SetZoomAt(new(ActualWidth / 2, ActualHeight / 2), 1);
        selectionOutlineMask=null;
        QueueSelectionContours();
        InvalidateVisual(); ViewChanged?.Invoke();
    }
    public void PanBy(double x, double y)
    {
        viewport.PanByViewDelta(new(x,y));
        selectionOutlineMask=null;
        InvalidateVisual(); ViewChanged?.Invoke();
    }
    internal Action<DrawingContext>? DrawRetouch { get; set; }
    internal Point ArtworkPoint(Point view)
    {
        var p = viewport.ViewToDocument(new(view.X,view.Y));
        return new(p.X,p.Y);
    }
    internal Color? SampleArtwork(Point p)
    {
        var result = Color.FromArgb(0,0,0,0);
        foreach (var item in items)
        {
            if (item.Opacity<=0 || !item.Bounds.Contains(p) || !images.TryGetValue(item.Path,out var image)) continue;
            int x=(int)((p.X-item.Bounds.X)*image.PixelWidth/item.Bounds.Width);
            int y=(int)((p.Y-item.Bounds.Y)*image.PixelHeight/item.Bounds.Height);
            if(x<0 || y<0 || x>=image.PixelWidth || y>=image.PixelHeight) continue;
            var pixel=new byte[4];
            BitmapSource source=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);
            source.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
            double a=pixel[3]/255d*item.Opacity, b=result.A/255d*(1-a), total=a+b;
            if(total<=0)continue;
            byte Mix(byte front,byte back)=>(byte)Math.Round((front*a+back*b)/total);
            result=Color.FromArgb((byte)Math.Round(total*255),Mix(pixel[2],result.R),Mix(pixel[1],result.G),Mix(pixel[0],result.B));
        }
        return result.A>0?Color.FromRgb(result.R,result.G,result.B):null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        using var timing = UiPerformance.Measure("image render");
        dc.DrawRectangle(Brush("WindowBrush"), null, new(0, 0, ActualWidth, ActualHeight));
        if (documentSize.Width <= 0) return;
        var origin = viewport.DocumentToView(new(0, 0));
        var canvas = new Rect(origin.X, origin.Y, documentSize.Width * Zoom, documentSize.Height * Zoom);
        if (checkerBrush == null)
        {
        var checker = new DrawingGroup();
        using (var tile = checker.Open())
        {
            tile.DrawRectangle(Brush("CheckerA"), null, new(0, 0, 24, 24));
            tile.DrawRectangle(Brush("CheckerB"), null, new(0, 0, 12, 12));
            tile.DrawRectangle(Brush("CheckerB"), null, new(12, 12, 12, 12));
        }
        checkerBrush = new DrawingBrush(checker) { TileMode = TileMode.Tile, Viewport = new(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
        // Theme resources have live bindings; snapshot their current colors.
        checkerBrush = checkerBrush.CloneCurrentValue(); checkerBrush.Freeze();
        }
        dc.DrawRectangle(checkerBrush, new Pen(Brush("BorderBrush"), 1), canvas);
        if (busy)
        {
            // While work runs, a drifting low-alpha noise adds up to 15% light to
            // the lighter checkerboard tiles only. It sits under the image scene,
            // so the shimmer appears exclusively through transparent pixels.
            busyNoise ??= new ImageBrush(NoiseTexture())
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new(noiseOffsetX, noiseOffsetY, NoiseTile, NoiseTile)
            };
            dc.PushClip(new RectangleGeometry(canvas));
            dc.PushOpacityMask(LightTileMask());
            dc.DrawRectangle(busyNoise, null, canvas);
            dc.Pop();
            dc.Pop();
        }
        dc.PushClip(new RectangleGeometry(canvas));
        dc.PushTransform(new MatrixTransform(Zoom, 0, 0, Zoom, origin.X, origin.Y));
        if (imageDrawing == null)
        {
        UiPerformance.Record("image scene rebuild", 0);
        imageDrawing = new DrawingGroup();
        using var scene = imageDrawing.Open();
        foreach (var item in items)
        {
            scene.PushOpacity(item.Opacity);
            if(!DrawCutPreview(scene,item))
            {
                if(draftPixels!=null && item.Id==draftOwner)scene.DrawImage(draftPixels,draftBounds??item.Bounds);
                else scene.DrawImage(images[item.Path],item.Bounds);
            }
            scene.Pop();
        }
        }
        if (!imageDrawing.IsFrozen && draftPixels is not WriteableBitmap) imageDrawing.Freeze();
        dc.DrawDrawing(imageDrawing);
        DrawRetouch?.Invoke(dc);
        dc.Pop();
        dc.Pop();
        // Keep the full stroke visible along the document's outer edges.
        DrawSelectionVisual();
        using var regionContext = regionVisual.RenderOpen();
        if(HideLayerGuides || DrawRetouch!=null)return;
        // Bézier geometry is already available while the worker and bitmap
        // decoder prepare the new pixels.
        DrawRegions(regionContext);
        DrawVertexSelectionBox(regionContext);DrawLattice(regionContext);DrawMergeArea(regionContext);
        PreviewFillPlacement(regionContext);
    }
    private void DrawSelectionVisual()
    {
        using var timing = UiPerformance.Measure("selection overlay");
        using var context = selectionVisual.RenderOpen();
        DrawSelectionOutlines(context);
    }
    private void DrawSelectionOutlines(DrawingContext dc)
    {
        if(HideLayerGuides || DrawRetouch!=null || selections.Count==0)return;
        var dpi=VisualTreeHelper.GetDpi(this);
        var texture=new ImageBrush(SelectionTexture())
        {
            TileMode=TileMode.Tile,
            ViewportUnits=BrushMappingMode.Absolute,
            Viewport=new(selectionTextureOffset/dpi.DpiScaleX,0,
                selectionTexture.PixelWidth/dpi.DpiScaleX,selectionTexture.PixelHeight/dpi.DpiScaleY)
        };
        RenderOptions.SetBitmapScalingMode(texture,BitmapScalingMode.NearestNeighbor);
        // Composite a viewport-sized pixel mask instead of asking WPF to tessellate
        // thousands of textured strokes with very large offscreen coordinates.
        // The mask is retained across animation frames; only the texture moves.
        selectionOutlineMask ??= BuildSelectionOutlineMask(dpi);
        var bounds=new Rect(selectionOutlinePixels.X/dpi.DpiScaleX,selectionOutlinePixels.Y/dpi.DpiScaleY,selectionOutlineMask.PixelWidth/dpi.DpiScaleX,
            selectionOutlineMask.PixelHeight/dpi.DpiScaleY);
        var mask=new ImageBrush(selectionOutlineMask)
        {
            ViewportUnits=BrushMappingMode.Absolute,Viewport=bounds,Stretch=Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(mask,BitmapScalingMode.NearestNeighbor);
        dc.PushOpacityMask(mask);
        dc.DrawRectangle(texture,null,bounds);
        dc.Pop();
    }
    private BitmapSource BuildSelectionOutlineMask(DpiScale dpi)
    {
        using var timing=UiPerformance.Measure("selection mask rebuild");
        int width=Math.Max(1,(int)Math.Ceiling(ActualWidth*dpi.DpiScaleX));
        int height=Math.Max(1,(int)Math.Ceiling(ActualHeight*dpi.DpiScaleY));
        var pixels=new byte[checked(width*height*4)];
        int minX=width,minY=height,maxX=-1,maxY=-1;
        foreach(var selection in selections)
        {
            if(!selectionContours.TryGetValue((selection.Path,selection.UseLuminance),out var edges))continue;
            // Wait for the pooled contour before drawing a newly zoomed-out view.
            if(selectionContourLevels.GetValueOrDefault((selection.Path,selection.UseLuminance))<ContourLevel(selection))continue;
            var bitmap=images[selection.Path];
            var origin=viewport.DocumentToView(new(selection.Bounds.X,selection.Bounds.Y));
            if(!new Rect(origin.X,origin.Y,selection.Bounds.Width*Zoom,selection.Bounds.Height*Zoom)
                .IntersectsWith(new Rect(-2,-2,ActualWidth+4,ActualHeight+4)))continue;
            double sx=selection.Bounds.Width*Zoom*dpi.DpiScaleX/bitmap.PixelWidth;
            double sy=selection.Bounds.Height*Zoom*dpi.DpiScaleY/bitmap.PixelHeight;
            double ox=origin.X*dpi.DpiScaleX,oy=origin.Y*dpi.DpiScaleY;
            foreach(var edge in edges)
            {
                double x1=ox+edge.X1*sx,y1=oy+edge.Y1*sy;
                double x2=ox+edge.X2*sx,y2=oy+edge.Y2*sy;
                if(x2<0 || y2<0 || x1>=width || y1>=height)continue;
                // Runs are axis-aligned and ordered. Clamp before converting to
                // integers so even maximum zoom only touches visible pixels.
                int left=(int)Math.Max(0,Math.Floor(x1)),top=(int)Math.Max(0,Math.Floor(y1));
                int right=(int)Math.Min(width-1,Math.Floor(x2)),bottom=(int)Math.Min(height-1,Math.Floor(y2));
                minX=Math.Min(minX,left);minY=Math.Min(minY,top);
                maxX=Math.Max(maxX,right);maxY=Math.Max(maxY,bottom);
                for(int y=top;y<=bottom;y++)
                    Array.Fill<byte>(pixels,255,(y*width+left)*4,(right-left+1)*4);
            }
        }
        // Limit opacity compositing to the occupied area, especially at overview
        // zooms where the selection occupies only a few pixels of a large view.
        selectionOutlinePixels=maxX<0?new(0,0,1,1):new(minX,minY,maxX-minX+1,maxY-minY+1);
        var area=selectionOutlinePixels;
        var cropped=new byte[area.Width*area.Height*4];
        for(int y=0;y<area.Height;y++)
            Array.Copy(pixels,((area.Y+y)*width+area.X)*4,cropped,y*area.Width*4,area.Width*4);
        var result=BitmapSource.Create(area.Width,area.Height,96*dpi.DpiScaleX,96*dpi.DpiScaleY,
            PixelFormats.Pbgra32,null,cropped,area.Width*4);
        result.Freeze();return result;
    }
    internal static StreamGeometry BuildContour(BitmapSource bitmap,bool useLuminance,int level=0)
    {
        var geometry=new StreamGeometry();
        using(var context=geometry.Open())
            foreach(var edge in BuildContourEdges(bitmap,useLuminance,level))
            {
                context.BeginFigure(new(edge.X1,edge.Y1),false,false);
                context.LineTo(new(edge.X2,edge.Y2),true,false);
            }
        geometry.Freeze();return geometry;
    }
    private static SelectionEdge[] BuildContourEdges(BitmapSource bitmap,bool useLuminance,int level)
    {
        using var timing = UiPerformance.Measure("contour build");
        var pixels=bitmap.Format==PixelFormats.Bgra32?bitmap:new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
        int step=1<<level,sourceWidth=pixels.PixelWidth,sourceHeight=pixels.PixelHeight,stride=sourceWidth*4;
        int width=(sourceWidth+step-1)/step,height=(sourceHeight+step-1)/step;
        var row=new byte[stride];
        var filled=new bool[width*height];
        // Pool the exact binary predicate, never filtered RGB/alpha. Max pooling
        // retains tiny islands; only display detail is merged. Row reads
        // also avoid an additional full-resolution RGBA scratch allocation.
        for(int y=0;y<sourceHeight;y++)
        {
            pixels.CopyPixels(new Int32Rect(0,y,sourceWidth,1),row,stride,0);
            int target=(y/step)*width;
            for(int x=0;x<sourceWidth;x++)
                if(row[x*4+3]==255 && (!useLuminance || row[x*4+2]==255))filled[target+x/step]=true;
        }

        var edges=new List<SelectionEdge>();
        {
            // Emit only alpha-transition runs. This traces the visible silhouette,
            // including holes, without constructing a geometry for every filled pixel.
            for(int y=0;y<=height;y++)
            {
                int x=0;
                while(x<width)
                {
                    bool Edge(int column)=>(y>0 && filled[(y-1)*width+column])!=(y<height && filled[y*width+column]);
                    while(x<width && !Edge(x))x++;
                    int start=x;while(x<width && Edge(x))x++;
                    if(start<x)edges.Add(new(Math.Min(start*step,sourceWidth),Math.Min(y*step,sourceHeight),Math.Min(x*step,sourceWidth),Math.Min(y*step,sourceHeight)));
                }
            }
            for(int x=0;x<=width;x++)
            {
                int y=0;
                while(y<height)
                {
                    bool Edge(int row)=>(x>0 && filled[row*width+x-1])!=(x<width && filled[row*width+x]);
                    while(y<height && !Edge(y))y++;
                    int start=y;while(y<height && Edge(y))y++;
                    if(start<y)edges.Add(new(Math.Min(x*step,sourceWidth),Math.Min(start*step,sourceHeight),Math.Min(x*step,sourceWidth),Math.Min(y*step,sourceHeight)));
                }
            }
        }
        return edges.ToArray();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (vertexGesture != null || dragVertex != null) { e.Handled = true; return; }
        var p = e.GetPosition(this);
        viewport.ZoomBy(new(p.X, p.Y), Math.Pow(1.15, e.Delta / 120.0));
        selectionOutlineMask=null;
        QueueSelectionContours();
        InvalidateVisual(); ViewChanged?.Invoke(); e.Handled = true;
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if(placeFill!=null)
        {
            if(e.ChangedButton==MouseButton.Left)
            {
                placementStart=placementEnd=e.GetPosition(this);
                CaptureMouse();
            }
            else CancelFillPlacement();
            e.Handled=true;return;
        }
        if (vertexGesture != null || dragVertex != null || panStart != null)
        {
            e.Handled = true;
            return;
        }
        if(e.ChangedButton==MouseButton.Left && BeginLattice(e.GetPosition(this))){e.Handled=true;return;}
        if(RegionMouseDown(e))return;
        if (e.ChangedButton is MouseButton.Left or MouseButton.Middle)
        {
            Focus();panStart=e.GetPosition(this);
            clickStart=e.ChangedButton==MouseButton.Left?panStart:null;panMoved=false;
            CaptureMouse();e.Handled=true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(placementStart!=null){placementEnd=e.GetPosition(this);InvalidateVisual();e.Handled=true;return;}
        if(latticePoint>=0){MoveLattice(e.GetPosition(this));e.Handled=true;return;}
        if(RegionMouseMove(e))return;
        if (panStart is not Point last) return;
        var next = e.GetPosition(this);
        if(clickStart is Point origin && !panMoved)
        {
            if(Math.Abs(next.X-origin.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(next.Y-origin.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            panMoved=true;last=origin;
        }
        PanBy(next.X - last.X, next.Y - last.Y);
        panStart = next;
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if(placementStart!=null && e.ChangedButton==MouseButton.Left){FinishFillPlacement(e.GetPosition(this));e.Handled=true;return;}
        if(latticePoint>=0 && e.ChangedButton==MouseButton.Left){latticePoint=-1;ReleaseMouseCapture();e.Handled=true;return;}
        if (EndVertexGesture(e.GetPosition(this), e.ChangedButton)) { e.Handled = true; return; }
        if (e.ChangedButton == MouseButton.Right) return;
        FinishRegionDrag();
        string? hit=e.ChangedButton==MouseButton.Left && clickStart!=null && !panMoved?HitImage(e.GetPosition(this)):null;
        panStart=clickStart=null;panMoved=false;ReleaseMouseCapture();
        if(hit!=null){ImageClicked?.Invoke(hit);e.Handled=true;}
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if(placementStart!=null)CancelFillPlacement();
        if (vertexGesture != null) CancelVertexDrag();
        else FinishRegionDrag();
        latticePoint=-1;panStart=clickStart=null;panMoved=false;base.OnLostMouseCapture(e);
    }

    private string? HitImage(Point viewPoint)
    {
        if(!imagePreparation.IsCompletedSuccessfully)return null;
        var point=viewport.ViewToDocument(new(viewPoint.X,viewPoint.Y));
        foreach(var item in items.AsEnumerable().Reverse())
        {
            if(item.Id==null || item.Opacity<=0 || !item.Bounds.Contains(new Point(point.X,point.Y)) ||
                !images.TryGetValue(item.Path,out var bitmap))continue;
            int x=(int)Math.Floor((point.X-item.Bounds.X)*bitmap.PixelWidth/item.Bounds.Width);
            int y=(int)Math.Floor((point.Y-item.Bounds.Y)*bitmap.PixelHeight/item.Bounds.Height);
            if(x<0 || y<0 || x>=bitmap.PixelWidth || y>=bitmap.PixelHeight)continue;
            BitmapSource pixels=bitmap.Format==PixelFormats.Bgra32 || bitmap.Format==PixelFormats.Pbgra32
                ? bitmap : new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);
            var sample=new byte[4];pixels.CopyPixels(new Int32Rect(x,y,1,1),sample,4,0);
            if(sample[3]>0)return item.Id;
        }
        return null;
    }
}
