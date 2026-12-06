using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunGpuMemoryTest()
    {
        var directory=Path.Combine(App.Artifacts, "gpu-memory-test");Directory.CreateDirectory(directory);
        var checks=new List<string>();var language=L.Language.Culture.Name;
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        async Task Capture()
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(directory,"status-bar.png"));encoder.Save(file);
        }
        try
        {
            L.ChangeLanguage("en-US");
            var parsed=GpuMemoryReader.Parse("1, Second GPU, 2048, 16384\n0, \"GPU, primary\", 4096, 8192\n");
            Check(parsed.Count==2 && parsed[0].Index==0 && parsed[0].Name=="GPU, primary" && parsed[0].FreeMiB==4096,"Driver CSV preserves GPU identity and converts numeric memory fields");
            Check(GpuMemoryReader.Parse("0, GPU, N/A, 8192\n1, GPU, -1, 8192\n2, GPU, 9000, 8192\n3, GPU, NaN, 8192\n4, GPU, 0, 0").Count==0,"Unavailable and invalid values are never displayed as real memory readings");
            Check(new GpuMemoryReading(0,"GPU",0,8192).Low && new GpuMemoryReading(0,"GPU",1500,24576).Low && !new GpuMemoryReading(0,"GPU",4096,8192).Low,"Low-memory colors cover zero headroom and relative pressure");
            var hardware=await GpuMemoryReader.ReadAsync(CancellationToken.None);
            Check(hardware.Count>0 && hardware.All(r=>r.TotalMiB>0 && r.FreeMiB<=r.TotalMiB),"Live NVIDIA driver query returns available and total VRAM without starting SAM");
            var work=new TaskCompletionSource();var calculation=RunBusy("Finding masks · a long SAM calculation can keep running while GPU memory updates",_=>work.Task,allowEditing:true);
            var pending=new TaskCompletionSource<IReadOnlyList<GpuMemoryReading>>();int requests=0;
            GpuMemoryRequest=_=>{requests++;return pending.Task;};
            var refresh=RefreshGpuMemory();await RefreshGpuMemory();
            Check(requests==1 && !refresh.IsCompleted && busy && !InteractionBlocked,"GPU polling is independent of calculation and never overlaps itself");
            bool dispatched=false;await Dispatcher.InvokeAsync(()=>dispatched=true,DispatcherPriority.Background);
            Check(dispatched,"Dispatcher remains responsive during a pending GPU query");
            pending.SetResult(parsed);await refresh;
            Check(gpuMemoryLabel.Text=="GPU 0 · VRAM 4.0 / 8.0 GiB free" && gpuMemoryLabel.ToolTip.ToString()!.Contains("Second GPU"),"Multiple adapters are identified individually rather than adding their VRAM");
            GpuMemoryRequest=_=>Task.FromResult<IReadOnlyList<GpuMemoryReading>>([new(0,"GPU",512,8192)]);await RefreshGpuMemory();
            Check(gpuMemoryLabel.Text=="VRAM 0.5 / 8.0 GiB free" && ReferenceEquals(gpuMemoryLabel.Foreground,B("WarningBrush")),"Low available VRAM is visible in amber while SAM remains busy");
            L.ChangeLanguage("pl-PL");
            Check(gpuMemoryLabel.Text.Contains("0,5") && gpuMemoryLabel.Text.Contains("wolne"),"VRAM labels and numeric formatting follow live language changes");
            L.ChangeLanguage("en-US");
            GpuMemoryRequest=_=>Task.FromException<IReadOnlyList<GpuMemoryReading>>(new TimeoutException("Simulated driver timeout"));await RefreshGpuMemory();
            Check(gpuMemoryLabel.Text=="VRAM unavailable" && ReferenceEquals(gpuMemoryLabel.Foreground,B("MutedBrush")),"Driver failure clears stale readings without interrupting calculation");
            GpuMemoryRequest=_=>Task.FromResult<IReadOnlyList<GpuMemoryReading>>([]);await RefreshGpuMemory();
            Check(gpuMemoryLabel.Text=="VRAM unavailable","Missing driver memory information is distinct from zero free VRAM");
            GpuMemoryRequest=_=>Task.FromResult(hardware);await RefreshGpuMemory();
            Check(!gpuMemoryUnavailable && gpuMemoryLabel.Text.Contains("GiB free") && busy && document==null,"Monitoring recovers and does not modify project or worker state");
            Width=MinWidth;Height=MinHeight;UpdateLayout();
            var footer=(FrameworkElement)gpuMemoryLabel.Parent;var bounds=gpuMemoryLabel.TransformToAncestor(footer).TransformBounds(new(0,0,gpuMemoryLabel.ActualWidth,gpuMemoryLabel.ActualHeight));
            Check(bounds.Left>=0 && bounds.Right<=footer.ActualWidth && gpuMemoryLabel.ActualWidth>=gpuMemoryLabel.DesiredSize.Width-gpuMemoryLabel.Margin.Left-gpuMemoryLabel.Margin.Right-1 && cancelButton.IsVisible,"VRAM and Cancel fit together at the minimum app width");
            await Capture();work.SetResult();await calculation;
            GpuMemoryRequest=token=>new TaskCompletionSource<IReadOnlyList<GpuMemoryReading>>().Task.WaitAsync(token);
            refresh=RefreshGpuMemory();var text=gpuMemoryLabel.Text;StopGpuMemory();await refresh;
            Check(!gpuMemoryPolling && !gpuMemoryTimer.IsEnabled && gpuMemoryLabel.Text==text,"Closing cancels pending monitoring and prevents late UI updates");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks,hardware}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{L.ChangeLanguage(language);dirty=false;closingApproved=true;Close();}
    }
}
