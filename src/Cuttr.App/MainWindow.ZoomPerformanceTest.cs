using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunZoomPerformanceTest()
    {
        var directory=Path.Combine(App.Artifacts, "zoom-performance");Directory.CreateDirectory(directory);
        var results=new List<object>();
        var checks=new List<string>();
        void Check(bool valid,string label){if(!valid)throw new InvalidOperationException(label);checks.Add(label);}
        try
        {
            // Exact masks and display pooling must agree on the opaque predicate.
            var pixels=new byte[33*33*4];
            for(int y=0;y<32;y++)for(int x=0;x<32;x++)
                if(x<8 || x>=24 || y<8 || y>=24)pixels[(y*33+x)*4+3]=255;
            pixels[(32*33+32)*4+3]=255;
            var mask=BitmapSource.Create(33,33,96,96,PixelFormats.Bgra32,null,pixels,33*4);mask.Freeze();
            var fine=ImageCanvas.BuildContour(mask,false);
            var coarse=ImageCanvas.BuildContour(mask,false,2);
            var pen=new Pen(Brushes.White,.1);
            Check(fine.StrokeContains(pen,new Point(8,16)) && coarse.StrokeContains(pen,new Point(8,16)),"Full and reduced outlines retain a visible hole");
            Check(coarse.Bounds==new Rect(0,0,33,33) && coarse.StrokeContains(pen,new Point(33,32.5)),"Tiny edge islands survive pooling without extending past image bounds");
            Check(ImageCanvas.BuildContour(mask,true,2).Bounds.IsEmpty,"Luminance selections exclude opaque nonwhite pixels");
            Check(fine.StrokeContains(pen,new Point(32,32.5)),"Full-resolution outlines retain exact single-pixel edges");
            liveNodePreview.IsChecked=false;
            await OpenPath(App.LegacyExample("example.cuttr"));
            SetMode("Source");regionToggle.IsChecked=false;UpdateCanvasRegions();
            await imageCanvas.WaitForImagesAsync();
            var scene=imageCanvas.DisplayedItems.ToArray();
            var outlines=scene.Select(i=>new SelectionItem(i.Path,i.Bounds)).ToArray();
            foreach(double zoom in new[]{.5,.14,.05,.01})
            foreach(bool selected in new[]{false,true})
            {
                imageCanvas.Fit();imageCanvas.ActualSize();imageCanvas.ZoomBy(zoom);
                imageCanvas.SetImages(scene,document!.Width,document.Height,selected:selected?outlines:[],animateSelection:false);
                await imageCanvas.WaitForImagesAsync();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var durations=new List<double>();
                for(int i=0;i<5;i++)
                {
                    var clock=Stopwatch.StartNew();
                    imageCanvas.PanBy(1,0);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var surface=new RenderTargetBitmap((int)imageCanvas.ActualWidth,(int)imageCanvas.ActualHeight,96,96,PixelFormats.Pbgra32);
                    surface.Render(imageCanvas);durations.Add(clock.Elapsed.TotalMilliseconds);
                    if(i==4 && selected)
                    {
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(surface));
                        using var file=File.Create(Path.Combine(directory,$"zoom-{zoom:F2}.png"));png.Save(file);
                    }
                }
                results.Add(new{zoom,selected,medianMs=durations.Order().ElementAt(2),maxMs=durations.Max()});
            }
            // Exercise rapid level changes followed by full detail, not just
            // settled snapshots at each scale.
            imageCanvas.ZoomBy(10);imageCanvas.ZoomBy(.05);imageCanvas.ActualSize();
            await imageCanvas.WaitForImagesAsync();
            Check(imageCanvas.Zoom==1 && imageCanvas.SelectionOutlineCount==outlines.Length,"Rapid zoom changes finish at full detail with the same selections");
            var restored=ImageCanvas.BuildContour(mask,false);
            Check(restored.ToString()==fine.ToString(),"Display simplification never modifies the exact source silhouette");
            if(App.UiErrorCount!=0)throw new InvalidOperationException("Unhandled rendering errors");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks,results}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",error=error.ToString(),checks,results}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
