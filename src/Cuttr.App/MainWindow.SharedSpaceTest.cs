using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunSharedSpaceTest()
    {
        var directory=Path.Combine(App.Root,"artifacts","shared-space");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool valid,string text){if(!valid)throw new InvalidOperationException(text);checks.Add(text);}
        async Task Capture(string name, FrameworkElement? target=null)
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=target??(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(directory,name+".png"));png.Save(stream);
        }
        try
        {
            await OpenPath(Path.Combine(directory,"fixture.cuttr"));SetMode("Source");
            var layer=document!.Layers[0];SelectLayerRow(layer);isolate.IsChecked=true;regionToggle.IsChecked=true;UpdatePreview();await imageCanvas.WaitForImagesAsync();imageCanvas.Fit();
            Check(document.CollapseSharedSpaces && document.SourceRegions.Any(r=>r.CollapseReport?.WeldedEdges>0),"Portable fixture contains finalized shared seams");
            inspectorTabs.SelectedItem=curveEditorTab;RefreshInspector();RefreshMaskSettings();UpdateLayout();
            Check(collapseSharedSpaces.IsChecked==true && liveFitSpeed.IsEnabled && regionFittingSettings.IsVisible,"Edit curves restores region fitting settings");
            liveFitSpeed.Text="0";Check(!CollapseFieldsValid && collapseValidation.IsVisible,"Invalid speed is visible and blocks commands");
            liveFitSpeed.Text="1.5";Check(Math.Abs(document.LiveFitSpeed-1.5)<1e-9,"Valid speed persists on the document");
            Undo();Check(Math.Abs(document.LiveFitSpeed-1)<1e-9,"Undo restores live fit settings");
            collapseSharedSpaces.IsChecked=false;collapseSharedSpaces.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            liveFitSpeed.Text="";
            Check(liveFitSpeed.Text=="" && !CollapseFieldsValid && !document.CollapseSharedSpaces,"Standalone fitting preserves incomplete numeric input while automatic fitting is off");
            liveFitSpeed.Text="1.5";Check(Math.Abs(document.LiveFitSpeed-1.5)<1e-9,"Standalone fitting accepts corrected numeric input");
            Undo();Undo();
            RefreshMaskSettings();await Capture("settings");
            var region=document.SourceRegions.First(r=>!r.IsAlpha && r.Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId!=null && v.EdgeKind=="cut"));
            var vertex=region.Contours.SelectMany(c=>c.Vertices).First(v=>v.SeamId!=null && v.EdgeKind=="cut");
            var before=Json.Encode(document.SourceRegions);
            var alphaBefore=Json.Encode(document.SourceRegions.Where(r=>r.IsAlpha));
            var sibling=document.SourceRegions.First(r=>!r.IsAlpha && r.Id!=region.Id && r.Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId==vertex.SeamId));
            var siblingBefore=Json.Encode(sibling.Contours);
            imageCanvas.SelectRegion(region.Id);imageCanvas.BeginDrag(vertex,"out");imageCanvas.MoveRegionPoint(new Point(vertex.OutX+1,vertex.OutY));imageCanvas.FinishRegionDrag();
            Check(Json.Encode(sibling.Contours)!=siblingBefore,"Moving a shared handle updates the neighboring contour");
            Check(Json.Encode(document.SourceRegions.Where(r=>r.IsAlpha))==alphaBefore,"Linked edits keep the cleaned alpha reference fixed");
            await SaveTo(Path.Combine(directory,"edited.cuttr"));
            Check(File.Exists(Path.Combine(directory,"edited.cuttr")),"Backend validates and saves linked edited geometry");
            Undo();Check(Json.Encode(document.SourceRegions)==before,"One undo restores both incident contours");
            var junction=document.SourceRegions.Where(r=>!r.IsAlpha).SelectMany(r=>r.Contours.SelectMany(c=>c.Vertices).Where(v=>v.JunctionId!=null).Select(v=>(Region:r,Vertex:v)))
                .GroupBy(p=>p.Vertex.JunctionId!).First(g=>g.Select(p=>p.Region.Id).Distinct().Count()==3).Key;
            var restored=document.SourceRegions.First(r=>r.Id==region.Id);DetachSharedEdges(restored);
            Check(restored.Contours.SelectMany(c=>c.Vertices).All(v=>v.SeamId==null),"Detach restores independent topology editing");
            var remainingNodes=document.SourceRegions.Where(r=>!r.IsAlpha && r.Id!=restored.Id)
                .SelectMany(r=>r.Contours.SelectMany(c=>c.Vertices).Where(v=>v.JunctionId==junction).Select(v=>(Region:r,Vertex:v))).ToArray();
            Check(remainingNodes.Length==2,"Detaching one region preserves the other two neighbors' junction");
            var detached=Json.Encode(restored.Contours);
            imageCanvas.SelectRegion(remainingNodes[0].Region.Id);imageCanvas.BeginDrag(remainingNodes[0].Vertex,"anchor");
            imageCanvas.MoveRegionPoint(new Point(remainingNodes[0].Vertex.X+.25,remainingNodes[0].Vertex.Y+.25));imageCanvas.FinishRegionDrag();
            Check(remainingNodes[0].Vertex.X==remainingNodes[1].Vertex.X && remainingNodes[0].Vertex.Y==remainingNodes[1].Vertex.Y,"Remaining junction edits stay synchronized after detachment");
            Check(Json.Encode(restored.Contours)==detached,"Detached region stays independent of remaining junction edits");
            await SaveTo(Path.Combine(directory,"detached.cuttr"));
            Undo();
            Undo();Check(document.SourceRegions.First(r=>r.Id==region.Id).Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId!=null),"Undo restores welded edge identities");
            DeleteEditableRegion(region.Id);
            var survivor=document.SourceRegions.First(r=>!r.IsAlpha && !r.Deleted && r.Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId==vertex.SeamId));
            var survivingVertex=survivor.Contours.SelectMany(c=>c.Vertices).First(v=>v.SeamId==vertex.SeamId);
            imageCanvas.SelectRegion(survivor.Id);imageCanvas.BeginDrag(survivingVertex,"out");imageCanvas.MoveRegionPoint(new Point(survivingVertex.OutX+.25,survivingVertex.OutY));imageCanvas.FinishRegionDrag();
            await SaveTo(Path.Combine(directory,"deleted-neighbor.cuttr"));
            Check(File.Exists(Path.Combine(directory,"deleted-neighbor.cuttr")),"Editing beside a deleted region remains saveable");
            Undo();Undo();
            layer=document.Layers[0];var alphaToggle=AlphaCutoutToggle(layer);alphaToggle.IsChecked=false;alphaToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(imageCanvas.DisplayedRegions.All(r=>!r.Region.IsAlpha || r.Region.IsRejected),"Source-layer icon hides the cleaned alpha reference");
            alphaToggle=AlphaCutoutToggle(layer);alphaToggle.IsChecked=true;alphaToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(imageCanvas.DisplayedRegions.Any(r=>r.Region.IsAlpha && !r.Region.IsRejected),"Source-layer icon restores the cleaned alpha reference");
            Check(regionDetails!.Children.OfType<System.Windows.Controls.ListBox>().Count()==0,"Edit curves omits the numbered vertex list");
            await FitCachedRegions(layer.Id);
            var fitted=Json.Encode(document.SourceRegions.Select(r=>r.Contours));
            await FitCachedRegions(layer.Id);
            Check(document.SourceRegions.Where(r=>!r.IsAlpha && !r.Deleted).All(r=>r.UncollapsedContours.Count>0),"Fitting-only calculation retains cached Bezier baselines");
            var afterContinue=Json.Encode(document.SourceRegions.Select(r=>r.Contours));
            ResetFittedRegions(layer.Id);
            Check(Json.Encode(document.SourceRegions.Select(r=>r.Contours))!=fitted || fitted==afterContinue,"Reset fit restores or preserves the expanded baseline");
            var zoom=imageCanvas.Zoom;
            imageCanvas.ZoomBy(new Point(40,40),1.3);
            Check(imageCanvas.Zoom>zoom,"Wheel-equivalent zoom remains usable around fitting");
            await SaveTo(Path.Combine(directory,"fitting-only.cuttr"));
            Check(File.Exists(Path.Combine(directory,"fitting-only.cuttr")),"Fitting-only result saves through the backend");
            await Capture("source");
            File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
