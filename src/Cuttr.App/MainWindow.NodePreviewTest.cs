using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunNodePreviewTest()
    {
        var directory=Path.Combine(App.Artifacts, "node-preview");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var item in Walk(child))yield return item;}
        }
        async Task WaitForDraft()
        {
            var limit=DateTime.UtcNow.AddSeconds(20);
            while((nodePreviewRunning || nodePreviewResults.Count==0) && DateTime.UtcNow<limit)await Task.Delay(30);
            Check(nodePreviewResults.Count==1 && !nodePreviewRunning,"Asynchronous cached preview completes");
        }
        try
        {
            await OpenPath(Path.Combine(App.Artifacts, "islands","fixture.cuttr"));SetMode("Nodes");
            var node=document!.PromptLists[0];graph.Select(node.Id);
            var original=Json.Encode(document);
            await WaitForDraft();
            var left=nodePreviewResults.Values.Single();
            Check(left.Found && left.Reused && Math.Max(left.Width,left.Height)<=256,"Connected prompt gets a low-resolution raw mask from cache");
            Check(!busy && graph.IsEnabled,"Preview leaves editing enabled");
            Check(Json.Encode(document)==original,"Draft does not modify final project data or segmentation");
            var field=Walk(graph).OfType<TextBox>().Single(t=>AutomationProperties.GetName(t)=="Prompts: "+node.Id);
            field.CaretIndex=field.Text.IndexOf('\n')+1;
            await WaitForDraft();
            var right=nodePreviewResults.Values.Single();
            Check(right.Prompt=="right eye","Caret selection previews the requested line, including Shared detections");
            var pending=new TaskCompletionSource<PromptPreview>();
            NodePreviewRequestOverride=(_,_,_)=>pending.Task;
            field.CaretIndex=0;nodePreviewTimer.Stop();
            var oldRequest=RefreshNodePreview();
            Check(nodePreviewRunning && !busy,"An outstanding request does not block the UI");
            field.CaretIndex=field.Text.IndexOf('\n')+1;
            pending.SetResult(left);await oldRequest;nodePreviewTimer.Stop();
            Check(nodePreviewResults.Count==0,"Late result from a previous prompt is discarded");
            int requests=0;
            NodePreviewRequestOverride=(_,_,_)=>{requests++;return Task.FromResult(right);};
            await RefreshNodePreview();
            Check(requests==1 && nodePreviewResults.Values.Single().Prompt=="right eye","Only the latest pending prompt is evaluated");
            liveNodePreview.IsChecked=false;liveNodePreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(nodePreviewKey==null && nodePreviewResults.Count==0 && !nodePreviewTimer.IsEnabled,"Disabling live preview clears stale status and stops scheduling");
            liveNodePreview.IsChecked=true;liveNodePreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));nodePreviewTimer.Stop();
            var finalOutputs=Json.Encode(document.Outputs);
            SetMode("Output");Check(nodePreviewKey==null,"Leaving Nodes stops pending preview work");
            Check(Json.Encode(document.Outputs)==finalOutputs,"Switching views preserves final cuts");
            // Entering Nodes follows the selected source layer; explicitly select
            // the prompt list whose draft this assertion requests.
            NodePreviewRequestOverride=null;SetMode("Nodes");graph.Select(node.Id);await WaitForDraft();
            graph.Fit();await Dispatcher.Yield(DispatcherPriority.Render);UpdateLayout();
            var surface=(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(directory,"ui.png")))encoder.Save(file);
            File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{nodePreviewTimer.Stop();dirty=false;closingApproved=true;Close();}
    }
}
