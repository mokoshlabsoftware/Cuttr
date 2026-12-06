using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunPerformanceTest()
    {
        var directory = Path.Combine(App.Artifacts, "ui-performance");
        Directory.CreateDirectory(directory);
        var results = new Dictionary<string, object>();
        var checks = new List<string>();
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        UiPerformance.Enabled = true;
        try
        {
            liveNodePreview.IsChecked = false;
            await OpenPath(App.LegacyExample("example.cuttr"));
            // This harness never enters stale Output or requests inference.
            async Task Sample(string name, Action action, int count = 30)
            {
                UiPerformance.Reset();
                long allocations = GC.GetTotalAllocatedBytes();
                for (int i = 0; i < count; i++)
                {
                    using (UiPerformance.Measure("action")) action();
                    var start = Stopwatch.GetTimestamp();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    UiPerformance.Record("dispatcher drain", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    await Task.Delay(5);
                }
                results[name] = new { timings = UiPerformance.Summary(), allocatedBytes = GC.GetTotalAllocatedBytes() - allocations,
                    workingSet = Environment.WorkingSet };
            }
            SetMode("Nodes");
            await Sample("nodes pan", () => graph.PanBy(2, 1));
            Check(UiPerformance.Count("control refresh")==0,"Graph pan does not refresh general controls");
            SetMode("Source");
            await imageCanvas.WaitForImagesAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Sample("source pan", () => imageCanvas.PanBy(2, 1));
            await Sample("isolation cycles", () => { isolate.IsChecked = isolate.IsChecked != true; UpdatePreview(); }, 20);
            Check(UiPerformance.Count("image decode")==0,"Warmed isolation reuses all full-resolution images");
            isolate.IsChecked = false; UpdatePreview();
            await imageCanvas.WaitForImagesAsync();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UiPerformance.Reset(); await Task.Delay(650);
            results["selection idle"] = UiPerformance.Summary();
            Check(UiPerformance.Count("image render")==0 && UiPerformance.Count("selection overlay")>0,"Marching ants redraw only the selection overlay");
            isolate.IsChecked = true; UpdatePreview();
            await imageCanvas.WaitForImagesAsync();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UiPerformance.Reset(); await Task.Delay(650);
            results["isolated idle"] = UiPerformance.Summary();
            Check(imageCanvas.SelectionOutlineCount==0 && UiPerformance.Count("image render")==0 && UiPerformance.Count("selection overlay")==0,
                "Isolated view has no selection outline or timer redraws");
            var png = new PngBitmapEncoder();
            var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this); png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(directory, "source.png"))) png.Save(file);
            RefreshList();
            var beforeRows = layerList.Items.OfType<ListBoxItem>().ToArray();
            RefreshList();
            Check(beforeRows.SequenceEqual(layerList.Items.OfType<ListBoxItem>()),"Unchanged layer refresh retains row controls");
            isolate.IsChecked=false;UpdatePreview();SetMode("Nodes");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);UiPerformance.Reset();await Task.Delay(350);
            Check(UiPerformance.Count("selection overlay")==0,"Hidden canvas stops selection animation");
            SetMode("Source");await imageCanvas.WaitForImagesAsync();
            var scene = imageCanvas.DisplayedItems.ToArray();
            var first=imageCanvas.DisplayedItems.First();
            imageCanvas.SetImages([first],document!.Width,document.Height);
            imageCanvas.SetImages(scene,document.Width,document.Height);
            await imageCanvas.WaitForImagesAsync();
            Check(scene.SequenceEqual(imageCanvas.DisplayedItems),"Latest scene wins when requests are superseded");
            bool rejected=false;
            imageCanvas.SetImages([new(Path.Combine(directory,"missing.png"),new Rect(0,0,10,10))],10,10);
            try { await imageCanvas.WaitForImagesAsync(); } catch (FileNotFoundException) { rejected=true; }
            Check(rejected && scene.SequenceEqual(imageCanvas.DisplayedItems),"Failed asynchronous decode preserves the complete previous scene");
            imageCanvas.SetImages(scene,document.Width,document.Height);await imageCanvas.WaitForImagesAsync();
            dirty=false;
            await OpenPath(Path.Combine(App.Artifacts, "regions","fixture.cuttr"));
            SetMode("Source");await imageCanvas.WaitForImagesAsync();
            var initial=CaptureSnapshot();
            UiPerformance.Reset();
            document!.Layers[0].Visible=!document.Layers[0].Visible;
            var visibility=CaptureSnapshot();
            Check(UiPerformance.Count("history geometry capture")==0 && initial.Geometry.Zip(visibility.Geometry).All(p=>ReferenceEquals(p.First,p.Second)),"Visibility history shares unchanged immutable geometry");
            var region=document.SourceRegions.First(r=>!r.IsAlpha);
            var vertex=region.Contours[0].Vertices[0];var originalX=vertex.X;
            imageCanvas.SetRegions([new(region,new Rect(0,0,document.Layers[0].Width,document.Layers[0].Height),worker.Asset(document.Layers[0].Image))],true,true);
            imageCanvas.SelectRegion(region.Id);imageCanvas.BeginDrag(vertex,"anchor");
            imageCanvas.MoveRegionPoint(new Point(vertex.X+1,vertex.Y));imageCanvas.FinishRegionDrag();
            var edited=CaptureSnapshot();
            Check(HistoryCodec.Restore(initial).SourceRegions.Single(r=>r.Id==region.Id).Contours[0].Vertices[0].X==originalX &&
                HistoryCodec.Restore(edited).SourceRegions.Single(r=>r.Id==region.Id).Contours[0].Vertices[0].X==vertex.X,
                "Point edits preserve prior immutable undo geometry and capture the changed region");
            Check(ImageAssetCache.CachedBytes<=ImageAssetCache.BudgetBytes,"Image reuse cache stays within its byte budget");
            // A deterministic dense-geometry workload compares the old checkpoint
            // algorithm with shared geometry on the same document and process.
            var dense = new Document { SourceRegions = Enumerable.Range(0,12).Select(index => new BezierRegion
            {
                Id="dense-"+index, Contours=[new BezierContour { Vertices=Enumerable.Range(0,2000).Select(i=>
                {
                    double angle=i*Math.PI/1000, x=100+80*Math.Cos(angle), y=100+80*Math.Sin(angle);
                    return new BezierVertex { X=x,Y=y,InX=x-.1,InY=y,OutX=x+.1,OutY=y };
                }).ToList() }]
            }).ToList() };
            HistoryCodec.Capture(dense);UiPerformance.Reset();
            for(int i=0;i<10;i++)
            {
                dense.GraphX=i;
                using(UiPerformance.Measure("legacy full checkpoint"))
                {
                    using var stream=new MemoryStream();
                    using var compressed=new BrotliStream(stream,CompressionLevel.Fastest,true);
                    JsonSerializer.Serialize(compressed,dense,Json.Options);
                }
                using(UiPerformance.Measure("shared geometry checkpoint"))HistoryCodec.Capture(dense);
            }
            results["24000-vertex history"] = UiPerformance.Summary();
            Check(UiPerformance.Count("history geometry capture")==0,"Dense geometry is not serialized again for viewport-only checkpoints");
            if (App.UiErrorCount != 0) throw new InvalidOperationException($"{App.UiErrorCount} unhandled UI errors during the performance run.");
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "passed",
                renderingTier = RenderCapability.Tier >> 16, checks, results }));
        }
        catch (Exception error)
        { File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(new { status = "failed", error = error.ToString(), checks, results })); }
        finally { dirty = false; closingApproved = true; Close(); }
    }
}
