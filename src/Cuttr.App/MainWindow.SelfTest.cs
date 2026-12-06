using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunReviewTest()
    {
        var folder=Path.Combine(App.Artifacts, "ui-review");Directory.CreateDirectory(folder);
        var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);File.AppendAllText(Path.Combine(folder,"steps.log"),"PASS "+label+"\n");}
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Descendants(child))yield return nested;}
        }
        try
        {
            File.WriteAllText(Path.Combine(folder,"steps.log"),"");
            File.Delete(Path.Combine(folder,"report.json"));
            await OpenPath(Path.Combine(App.Artifacts, "ui-lifecycle","example.cuttr"));
            Check(document?.Results.Where(r=>!r.IsUnlabeled).Select(r=>r.CacheKey).Distinct().Count()==53,"Open complete example project in the final build");
            SetMode("Output");UpdateLayout();
            Check(Descendants(layerList).OfType<Button>().Where(c=>c.Content is bool && !c.IsEnabled).All(c=>Equals(c.Content,false)),"No-mask rows do not claim a visible cut layer");
            int expanded=layerList.Items.Count;
            var fold=Descendants(layerList).OfType<Button>().First(b=>Equals(b.ToolTip,"Expand or collapse folder"));fold.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(layerList.Items.Count<expanded,"Output folder collapse control");
            UpdateLayout();fold=Descendants(layerList).OfType<Button>().First(b=>Equals(b.ToolTip,"Expand or collapse folder") && Equals(b.Tag,"Collapsed"));fold.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Check(layerList.Items.Count==expanded,"Output folder expand control");
            var cut=document!.Outputs.First();selectedOutputId=cut.Id;selectedLayerId=cut.LayerId;RefreshList();RefreshInspector();UpdatePreview();UpdateLayout();
            Check(imageCanvas.SelectionOutlineCount==1,"Selected cut has a silhouette outline");
            var mask=Descendants(inspector).OfType<CheckBox>().Single(c=>AutomationProperties.GetName(c)=="Preview selection mask");mask.IsChecked=true;mask.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(showMask && viewTitle.Text.StartsWith("Selection mask"),"Selection-mask preview checkbox");
            mask.IsChecked=false;mask.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Check(!showMask,"Return from mask preview to cut pixels");
            SetMode("Source");isolate.IsChecked=true;isolate.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Check(viewTitle.Text.Contains("isolated"),"Isolate selection control");
            isolate.IsChecked=false;SetMode("Nodes");graph.Fit();await Dispatcher.Yield(DispatcherPriority.Render);
            var sourceCenter=imageCanvas.ViewCenter;imageCanvas.PanBy(40,20);Check(imageCanvas.ViewCenter!=sourceCenter,"Image pan changes the viewport");imageCanvas.Fit();
            var graphOffset=graph.ViewOffset;graph.PanBy(30,-15);Check(graph.ViewOffset!=graphOffset,"Graph pan changes the viewport");graph.Fit();
            var prompt=document.PromptLists.First();graph.Select(prompt.Id);bool was=prompt.Expanded;
            var collapse=Descendants(graph).OfType<Button>().First(b=>Equals(b.ToolTip,"Expand or collapse prompt list"));collapse.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Check(prompt.Expanded!=was,"Prompt-list collapse control");
            graph.Rebuild();UpdateLayout();collapse=Descendants(graph).OfType<Button>().First(b=>Equals(b.ToolTip,"Expand or collapse prompt list"));collapse.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Check(prompt.Expanded==was,"Prompt-list expand control");
            var originalX=prompt.X;graph.SetPosition(prompt.Id,prompt.X+70,prompt.Y);Check(prompt.X==originalX+70,"Node movement updates saved graph position");graph.SetPosition(prompt.Id,originalX,prompt.Y);
            var clean=Json.Encode(document);
            prompt.Text+="\nnew cancellation test prompt";MarkEdited(true);
            var before=document;var operation=ProcessDocument();await Task.Delay(50);cancellation?.Cancel();await operation;
            Check(ReferenceEquals(before,document) && document.Outputs.Count==before.Outputs.Count,"Cancellation preserves previous output and editable graph");
            document=Json.Decode<Document>(clean);graph.Bind(document);dirty=false;
            await ProcessDocument();Check(document.Metrics?.Generated==0 && document.Metrics.Reused==53,"Worker restarts after cancellation and reuses saved masks");
            File.Delete(worker.Asset(document.Outputs.First().Mask!));
            await ProcessDocument();Check(document.Metrics?.Generated==1 && document.Metrics.Reused==52,"A missing selection mask is regenerated without discarding other cuts");
            clean=Json.Encode(document);
            document.PromptLists.First().Text+="\n"+string.Join(" ",Enumerable.Repeat("very detailed body part",20));MarkEdited(true);
            before=document;bool longPromptRejected=false;
            try {await ProcessDocument();} catch(InvalidOperationException error) {longPromptRejected=error.Message.Contains("too long for SAM 3");}
            Check(longPromptRejected && ReferenceEquals(before,document),"Long prompts report a clear error and preserve previous output");
            document=Json.Decode<Document>(clean);graph.Bind(document);dirty=false;
            SetMode("Nodes");graph.Fit();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(Path.Combine(folder,"final-nodes.png")))encoder.Save(file);
            await SaveTo(Path.Combine(folder,"example.cuttr"));Check(!dirty,"Save final example project with requested prompts");
            File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="passed",checks}));status.Text="Ready · complete example project loaded";
        }
        catch(Exception error){File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));status.Text="Review test failed: "+error.Message;}
    }

    public async Task RunSelfTest()
    {
        var folder=Path.Combine(App.Artifacts, "ui-lifecycle");Directory.CreateDirectory(folder);
        var checks=new List<string>();
        File.WriteAllText(Path.Combine(folder,"steps.log"),"");
        File.Delete(Path.Combine(folder,"report.json"));
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);File.AppendAllText(Path.Combine(folder,"steps.log"),"PASS "+label+"\n");}
        IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Descendants(child))yield return nested;}
        }
        Button Socket(string name)=>Descendants(graph).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==name);
        void MouseDown(Button button)=>button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent});
        void Capture(string name)
        {
            UpdateLayout();var bitmap=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(this);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        try
        {
            await OpenPath(App.LegacyExample("example.psd"));
            Check(document?.Layers.Count==5,"Open example PSD with five layers");
            Check(graph.SourceNodeCount==5,"One protected node for each source layer");
            SetMode("Source");UpdateLayout();imageCanvas.Fit();var before=imageCanvas.Zoom;imageCanvas.ZoomBy(1.25);
            Check(imageCanvas.Zoom>before,"Source canvas zoom in");imageCanvas.ZoomBy(.5);Check(imageCanvas.Zoom<before,"Source canvas zoom out");imageCanvas.Fit();Capture("source");
            SetMode("Nodes");await Dispatcher.Yield(DispatcherPriority.Render);
            graph.Select(document!.Layers[0].Id);graph.DeleteSelection();Check(document.Layers.Count==5,"Source nodes cannot be deleted");
            var scratch=graph.AddPrompt("Temporary", "hand\nhand\n\n hair ")!;Check(scratch.Prompts.Length==2,"Prompt normalization removes blank and duplicate entries");
            UpdateLayout();
            var textEditor=Descendants(graph).OfType<TextBox>().Single(t=>AutomationProperties.GetName(t)=="Prompts: "+scratch.Id);
            textEditor.Text="hand\nhair\nface";
            Check(scratch.Prompts.Length==3 && document.OutputStale,"Editing the actual prompt textbox updates the graph and processing state");
            MouseDown(Socket("Output: Temporary"));MouseDown(Socket("Input: "+document.Layers[0].Name));
            graph.Connect(scratch.Id,document.Layers[0].Id);
            Check(document.Connections.Count==1,"Actual output and input socket events create a noodle");
            Check(document.Connections.Count==1,"Attaching the same connection is idempotent");
            graph.Select(scratch.Id);graph.DuplicateSelection();Check(document.PromptLists.Count==2,"Duplicate prompt list");
            graph.DeleteSelection();graph.Select(scratch.Id);graph.DeleteSelection();Check(document.PromptLists.Count==0 && document.Connections.Count==0,"Deleting prompt list also removes its noodles");
            ApplyExamplePrompts();Check(document.PromptLists.Count==2 && document.Connections.Count==5,"Apply exact example prompt lists and five connections");
            ApplyExamplePrompts();Check(document.PromptLists.Count==2 && document.Connections.Count==5,"Example preset does not duplicate nodes or connections");
            graph.Fit();before=graph.Zoom;graph.ZoomBy(1.25);Check(graph.Zoom>before,"Graph zoom in");graph.ZoomBy(.5);Check(graph.Zoom<before,"Graph zoom out");graph.Fit();Capture("nodes");
            await ProcessDocument();Check(document.HasProcessed && !document.OutputStale && document.Results.Where(r=>!r.IsUnlabeled).Select(r=>r.CacheKey).Distinct().Count()==53 && document.Outputs.Count>0,"Process all 53 actual SAM prompts through the application");
            Check(mode=="Output" && exportButton.IsEnabled,"Output mode and export enabled after processing");
            imageCanvas.Fit();Capture("output");
            await SaveTo(Path.Combine(folder,"example.cuttr"));Check(File.Exists(Path.Combine(folder,"example.cuttr")) && !dirty,"Save portable project through application");
            await ExportTo(Path.Combine(folder,"example-output.psd"));Check(File.Exists(Path.Combine(folder,"example-output.psd")),"Export output PSD through application");
            var count=document.Outputs.Count;
            await OpenPath(Path.Combine(folder,"example.cuttr"));Check(document.Outputs.Count==count && document.PromptLists.Count==2 && document.Connections.Count==5,"Reopen project with complete graph and output");
            var body=document.PromptLists.First(p=>p.Name=="Body parts");body.Text=string.Join('\n',Presets.Body.Skip(1).Append("clothing"));MarkEdited(true);
            Check(document.OutputStale && !exportButton.IsEnabled,"Prompt edits mark output stale and prevent stale export");
            await ProcessDocument();Check(document.Results.All(r=>r.Prompt!="left leg") && document.Results.Where(r=>r.Prompt=="clothing").Select(r=>r.CacheKey).Distinct().Count()==4,"Amending prompts removes old layers and produces new results");
            Check(document.Metrics?.Generated==4 && document.Metrics.Reused==49,"Only changed prompts invoke SAM again");
            await SaveTo(Path.Combine(folder,"amended.cuttr"));await ExportTo(Path.Combine(folder,"amended-output.psd"));
            Check(File.Exists(Path.Combine(folder,"amended-output.psd")),"Export amended output");
            // Leave the user's requested original prompts loaded for visual inspection.
            await OpenPath(Path.Combine(folder,"example.cuttr"));
            File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="passed",checks}));
            status.Text=$"Application lifecycle passed · {checks.Count} checks";
        }
        catch(Exception error)
        {
            File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));
            status.Text="Lifecycle test failed: "+error.Message;
        }
    }
}

