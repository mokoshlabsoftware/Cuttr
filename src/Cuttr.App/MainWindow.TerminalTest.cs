using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunTerminalTest()
    {
        var folder=Path.Combine(App.Artifacts, "terminal");Directory.CreateDirectory(folder);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        async Task Capture(FrameworkElement surface,string name)
        {
            surface.UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        try
        {
            AppLog.Write("Test","Entry before opening terminal");
            await RunBusy("Testing terminal during processing",async token=>
            {
                ShowLogTerminal();ShowLogTerminal();
                Check(Application.Current.Windows.OfType<LogTerminalWindow>().Count()==1,"Terminal is available during processing and opens only once");
                var response=await worker.Send<JsonElement>("ping",token:token);
                Check(response.GetProperty("status").GetString()=="ready","Worker protocol remains readable");
            });
            try { await worker.Send<JsonElement>("terminal_test_unknown_operation"); }
            catch(InvalidOperationException) { }
            // A subsequent reply ensures the worker continues after a failed operation.
            await worker.Send<JsonElement>("ping");
            await Task.Run(()=>Parallel.For(0,30,i=>AppLog.Write("Test background",$"Background entry {i}")));
            var terminal=Application.Current.Windows.OfType<LogTerminalWindow>().Single();terminal.RefreshLog();
            var view=((DockPanel)terminal.Content).Children.OfType<TextBox>().Single();
            Check(view.Text.Contains("Entry before opening terminal") && view.Text.Contains("Background entry 29"),"Terminal includes history and live background output");
            // stderr delivery is asynchronous; wait with dispatcher yielding.
            for(int i=0;i<20 && !AppLog.ReadAfter(0).Text.Contains("Traceback");i++)await Task.Delay(100);
            var all=AppLog.ReadAfter(0).Text;
            Check(all.Contains("Traceback") && all.Contains("Unknown operation") && all.Contains("Completed ping"),"Full worker traceback, error and request timings are logged");
            AppLog.SaveCopy(Path.Combine(folder,"saved-session.log"));
            Check(File.ReadAllText(Path.Combine(folder,"saved-session.log")).Contains("Entry before opening terminal"),"Saving exports the full session log");
            terminal.RefreshLog();await Capture(terminal,"terminal");
            terminal.Close();ShowLogTerminal();terminal=Application.Current.Windows.OfType<LogTerminalWindow>().Single();terminal.RefreshLog();
            Check(((DockPanel)terminal.Content).Children.OfType<TextBox>().Single().Text.Contains("Entry before opening terminal"),"Closing and reopening retains logs");
            terminal.Close();
            var real=Path.Combine(App.Artifacts, "regions","real.cuttr");
            if(File.Exists(real))
            {
                await OpenPath(real);SetMode("Source");
                var source=document!.Layers.Single(l=>l.Name=="schoolUniform");
                SelectLayerRow(source);RefreshList();RefreshInspector();regionToggle.IsChecked=false;UpdatePreview();
                imageCanvas.FitSelection(new(source.Left,source.Top,source.Width,source.Height));
                await Capture((FrameworkElement)Content,"school-uniform-before");
                var head=document.SourceRegions.Where(r=>r.LayerId!=source.Id).Select(r=>Json.Encode(r)).ToArray();
                document.Connections.RemoveAll(c=>c.LayerId==source.Id);
                await CreateLayerRegions();
                Check(document.SourceRegions.Where(r=>r.LayerId!=source.Id).Select(r=>Json.Encode(r)).SequenceEqual(head),"Creating alpha on another layer preserves all previous regions");
                Check(imageCanvas.DisplayedRegions.All(r=>r.Region.LayerId==source.Id),"Switching from head to uniform displays only the selected layer's regions");
                await Capture((FrameworkElement)Content,"school-uniform-regions");
            }
            File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="passed",checks,log=AppLog.FilePath}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
