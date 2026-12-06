using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunCleanupTest()
    {
        var directory=Path.Combine(App.Root,"artifacts","cleanup-ui");
        Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string message)
        {if(!value)throw new InvalidOperationException(message);checks.Add(message);}
        try
        {
            await OpenPath(Path.Combine(directory,"fixture.cuttr"));
            artifactThreshold.Text="10";minIslandAlpha.Text="4";
            await ProcessDocument();
            Check(document!.Metrics!.RejectedPixels>0,"Processing excludes rejected source and SAM pixels");
            SetMode("Output");await EnsureOutput();
            Check(OutlinePreviewReady && document.Outputs.Count>0,"Cleaned output has a prepared outline preview");
            SetMode("Source");selectedLayerId=document.Layers.First(l=>l.HasPixels).Id;
            isolate.IsChecked=true;regionToggle.IsChecked=true;regionPoints.IsChecked=false;
            UpdatePreview();await imageCanvas.WaitForImagesAsync();FitSelection();
            await Dispatcher.Yield(DispatcherPriority.Render);
            Check(imageCanvas.DisplayedRegions.Any(r=>r.Region.IsRejected && r.Region.IsAlpha),"Rejection diagnostics are visible and read-only");
            var bitmap=new RenderTargetBitmap((int)imageCanvas.ActualWidth,(int)imageCanvas.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(imageCanvas);
            var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
            bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
            var warning=((SolidColorBrush)B("WarningBrush")).Color;
            Check(Enumerable.Range(0,pixels.Length/4).Count(i=>pixels[i*4]==warning.B && pixels[i*4+1]==warning.G && pixels[i*4+2]==warning.R)>20,"Rejected contours use the diagnostic palette color");
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(directory,"rejected-regions.png")))encoder.Save(file);
            projectPath=Path.Combine(directory,"saved.cuttr");await SaveProject(false);await OpenPath(projectPath);
            Check(document!.SourceRegions.Any(r=>r.IsRejected),"Save/reload retains rejection diagnostics");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error)
        {File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally {dirty=false;closingApproved=true;Close();}
    }
}
