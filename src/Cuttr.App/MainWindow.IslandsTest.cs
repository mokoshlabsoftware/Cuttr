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
    public async Task RunIslandsTest()
    {
        var directory=Path.Combine(App.Artifacts, "islands");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);}
        void Select(CutLayer cut)
        {
            selectedLayerId=cut.LayerId;selectedOutputId=cut.Id;selectedFolderId=null;
            RefreshList();RefreshInspector();UpdatePreview();
        }
        CheckBox Split() => inspector.Children.OfType<CheckBox>().Single(c=>AutomationProperties.GetName(c)=="Separate alpha islands");
        try
        {
            await OpenPath(Path.Combine(directory,"fixture.cuttr"));SetMode("Output");
            Check(document!.SplitIslands && document.Outputs.Count(c=>!c.IsUnlabeled)==2,"Island metadata survives Python to C# project loading");
            Check(document.Outputs.Count(c=>c.IsUnlabeled && c.Label=="unlabeled")==1,"Unassigned source pixels appear as one unlabeled layer");
            Check(document.Metrics?.CoverageVerified==true && document.Metrics.SourcePixels==document.Metrics.AssignedPixels+document.Metrics.UnlabeledPixels,"Processing verifies complete source pixel coverage");
            Check(!ShowingOutlined && OutlinePreviewReady && document.Outputs.All(c=>c.OutlineData!=null),"Prepared outlines load immediately even with preview off");
            var first=document.Outputs[0];var second=document.Outputs[1];
            Check(first.Label=="eye · image left" && second.Label=="eye · image right","Spatial labels distinguish cuts without guessing anatomical side");
            Select(first);
            maskOverride.IsChecked=true;maskOverride.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));maskOutline.Text="2.5";
            Check(document.MaskAdjustments.Single().CutId==first.Id,"Override addresses only one island");
            Select(second);Check(SelectedMaskAdjustment==null && maskOutline.Text=="0","Sibling retains default outline");
            document.MaskAdjustments.Clear();
            document.MaskAdjustments.Add(new(){LayerId=first.LayerId,Prompt=first.Prompt,MaskOutline=1,MaskFeather=.5});
            Select(first);maskOutline.Text="3";
            Check(document.MaskAdjustments.Single(s=>s.CutId==first.Id).MaskOutline==3 && document.MaskAdjustments.Single(s=>s.CutId==second.Id).MaskOutline==1,"Editing legacy prompt settings preserves the sibling values");
            first.Visible=false;document.Results.Single(r=>r.Id==first.Id).Visible=false;
            await SaveTo(Path.Combine(directory,"ui-saved.cuttr"));
            await OpenPath(Path.Combine(directory,"ui-saved.cuttr"));await ProcessDocument();
            Check(document!.Metrics?.Generated==0 && document.Metrics.Reused==2 && document.Outputs.Count(c=>!c.IsUnlabeled)==2,"Serialized island project reprocesses without SAM inference or duplicate layers");
            Check(OutlinePreviewReady && !ShowingOutlined,"Process calculates outlines before reporting completion");
            first=document.Outputs.Single(c=>c.Id==first.Id);second=document.Outputs.Single(c=>c.Id==second.Id);
            Check(!first.Visible && second.Visible && document.MaskAdjustments.Count==2,"Independent visibility and settings survive save and reprocessing");
            Select(first);var split=Split();split.IsChecked=false;split.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(document.OutputStale && !exportButton.IsEnabled,"Changing island mode requires reprocessing");
            await ProcessDocument();Check(document!.Outputs.Count(c=>!c.IsUnlabeled)==1 && document.Metrics?.Generated==0,"Disabling island splitting rebuilds the original prompt union from cache");
            Select(document.Outputs[0]);split=Split();split.IsChecked=true;split.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await ProcessDocument();Check(document!.Outputs.Count(c=>!c.IsUnlabeled)==2 && document.Metrics?.Generated==0,"Reenabling splitting restores the two cuts");
            Select(document.Outputs[0]);isolate.IsChecked=true;UpdatePreview();FitSelection();
            Check(imageCanvas.DisplayedItems.Count==1,"Island can be isolated independently");
            var unlabeled=document.Outputs.Single(c=>c.IsUnlabeled);Select(unlabeled);
            Check(!maskOverride.IsEnabled,"Unlabeled remainder is protected from outline overrides");
            outlinedPreview.IsChecked=true;outlinedPreview.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(OutlinePreviewReady && !busy && DisplayCut(unlabeled)?.Image==unlabeled.Image,"Prepared outlined view opens immediately and retains the exact remainder");
            var exportDirectory=Path.Combine(directory,"export-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(exportDirectory);
            await ExportTo(Path.Combine(exportDirectory,"ui-parts.psd"));
            Check(File.Exists(Path.Combine(exportDirectory,"ui-parts.psd")) && Directory.GetFiles(exportDirectory).Length==1,"UI exports only one outlined PSD with split cuts");
            await Dispatcher.Yield(DispatcherPriority.Render);UpdateLayout();
            var surface=(FrameworkElement)Content;
            var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(directory,"ui.png")))encoder.Save(file);
            File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
