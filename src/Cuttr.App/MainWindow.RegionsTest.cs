using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunRegionsTest()
    {
        var directory=Path.Combine(App.Artifacts, "regions");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);checks.Add(label);File.WriteAllLines(Path.Combine(directory,"ui-steps.log"),checks);}
        async Task Capture(string name)
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(directory,name+".png"));encoder.Save(file);
        }
        IEnumerable<DependencyObject> PromptControls(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);yield return child;
                foreach(var nested in PromptControls(child))yield return nested;
            }
        }
        TextBox PromptInput(DependencyObject panel){UpdateLayout();return PromptControls(panel).OfType<TextBox>().Single(t=>t.Tag is string);}
        async Task EditPrompts(DependencyObject panel,string text)
        {
            var input=PromptInput(panel);input.Text=text;
            input.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,0,input,null){RoutedEvent=System.Windows.Input.Keyboard.LostKeyboardFocusEvent});
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        try
        {
            await OpenPath(Path.Combine(directory,"fixture.cuttr"));SetMode("Source");
            var source=document!.Layers.First(l=>l.HasPixels);var sourceId=source.Id;
            SelectLayerRow(source);RefreshList();RefreshInspector();UpdateLayout();
            if(!layerPromptsOpen)ToggleLayerPrompts();
            DockLayers("Left");
            Check(PromptInput(layerPromptRows).IsEnabled && LayerPromptLists(source).Count==1,"A connected layer edits its single prompt node");
            var initial=Json.Encode(document);
            document.Connections.RemoveAll(c=>c.LayerId==source.Id);MarkEdited(true);RefreshLayerPrompts();
            UpdateLayout();
            var createPromptNode=PromptControls(layerPromptRows).OfType<Button>().Single(b=>Equals(b.Content,L.Get("EB6zWE")));
            Check(!PromptControls(layerPromptRows).OfType<TextBox>().Any() && createPromptNode.IsVisible,"Disconnected layer shows Create prompt node without an unattached prompt editor");
            int nodes=document.PromptLists.Count;
            createPromptNode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var node=LayerPromptLists(source).Single();
            Check(document.PromptLists.Count==nodes+1 && PromptInput(layerPromptRows).IsEnabled,"Create prompt node creates and attaches exactly one node");
            CreateLayerPromptNode();graph.Connect(document.PromptLists.First(n=>n.Id!=node.Id).Id,source.Id);
            Check(document.Connections.Count(c=>c.LayerId==source.Id)==1,"Repeated creation and graph connection cannot attach a second node");
            var other=document.Layers.First(l=>l.Id!=source.Id);
            document.Connections.RemoveAll(c=>c.LayerId==other.Id);graph.Connect(node.Id,other.Id);
            await EditPrompts(layerPromptRows,"new detail");
            Check(node.Prompts.Contains("new detail") && LayerPromptLists(other).Single()==node && PromptInput(inspector).Text==node.Text,"Layer multiline edits update the shared node and inspector");
            await EditPrompts(inspector,"revised detail\nsecond detail");
            Check(node.Prompts.SequenceEqual(new[]{"revised detail","second detail"}) && PromptInput(layerPromptRows).Text==node.Text,"Inspector multiline edits update the layer editor");
            foreach(var panel in new DependencyObject[]{layerPromptRows,inspector})
            {
                var options=PromptControls(panel).OfType<Button>().Single(b=>Equals(b.Content,"⋯"));
                options.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(options.ContextMenu.IsOpen && options.ContextMenu.Items.OfType<MenuItem>().Select(m=>m.Header).SequenceEqual(new[]{L.Get("Dfsz9b")}) &&
                    PromptControls(panel).OfType<Button>().Count(b=>Equals(b.Content,L.Get("EZhMYq")) || Equals(b.Content,L.Get("CicDca")))==2,"Prompt editor exposes Load/Save buttons and opens its collection menu");
                options.ContextMenu.IsOpen=false;
            }
            await EditPrompts(layerPromptRows,"");
            Check(node.Prompts.Length==0 && document.Connections.Count(c=>c.PromptListId==node.Id)==2,"Clearing the multiline editor retains the shared node and connections");
            Restore(initial);source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            await CreateLayerRegions();
            Check(imageCanvas.DisplayedRegions.Count==4 && imageCanvas.DisplayedRegions.Count(r=>!r.Region.IsAlpha)==3,"Create all regions places every prompt plus alpha on the source canvas");
            Check(!PromptControls(layerPromptRows).OfType<Button>().Any(b=>Equals(b.Content,"▷")),"Prompt editor has no per-prompt play buttons");
            Check(document.SourceRegions.All(r=>r.IsAlpha || r.RawMask!=null),"Generated regions retain portable SAM evidence");
            var oldRegion=imageCanvas.DisplayedRegions.First(r=>!r.Region.IsAlpha);
            var oldVertex=oldRegion.Region.Contours[0].Vertices[0];var oldPosition=new Point(oldVertex.X,oldVertex.Y);
            imageCanvas.SelectRegion(oldRegion.Region.Id);imageCanvas.BeginDrag(oldVertex,"anchor");
            SelectLayerRow(document.Layers.First(l=>l.Id!=sourceId));UpdatePreview();
            imageCanvas.MoveRegionPoint(new(oldPosition.X+15,oldPosition.Y+15));imageCanvas.FinishRegionDrag();imageCanvas.ReleaseMouseCapture();
            Check(oldVertex.X==oldPosition.X && oldVertex.Y==oldPosition.Y,"Switching layers cancels old region drag state without editing either layer");
            SelectLayerRow(source);UpdatePreview();
            var unchanged=CaptureSnapshot();await PreviewLayerPrompt("right eye");
            Check(imageCanvas.ActiveRegionId==document.SourceRegions.Single(r=>r.LayerId==sourceId && r.Prompt=="right eye").Id && unchanged.SequenceEqual(CaptureSnapshot()),"Selecting an existing prompt region does not regenerate it or edit the document");
            isolate.IsChecked=true;UpdatePreview();FitSelection();await Capture("source-regions");isolate.IsChecked=false;
            var editable=imageCanvas.DisplayedRegions.First(r=>!r.Region.IsAlpha && r.Region.Prompt=="left eye");
            imageCanvas.SelectRegion(editable.Region.Id);
            var vertex=editable.Region.Contours[0].Vertices[0];double previousX=vertex.X,previousY=vertex.Y;
            var regionId=editable.Region.Id;var vertexId=vertex.Id;
            imageCanvas.BeginDrag(vertex,"anchor");imageCanvas.MoveRegionPoint(new(previousX+8,previousY+4));imageCanvas.FinishRegionDrag();imageCanvas.ReleaseMouseCapture();
            Check(vertex.X==previousX+8 && editable.Region.Edited && document.OutputStale,"Dragging a vertex edits geometry and marks output stale");
            Undo();var undone=document!.SourceRegions.Single(r=>r.Id==regionId).Contours.SelectMany(c=>c.Vertices).Single(v=>v.Id==vertexId);
            Check(undone.X==previousX && undone.Y==previousY,"One undo restores the entire vertex drag");
            Redo();var redone=document!.SourceRegions.Single(r=>r.Id==regionId).Contours.SelectMany(c=>c.Vertices).Single(v=>v.Id==vertexId);
            Check(redone.X==previousX+8,"Redo restores the region edit");
            imageCanvas.SelectRegion(regionId);double outX=redone.OutX,outY=redone.OutY;
            imageCanvas.BeginDrag(redone,"out");imageCanvas.MoveRegionPoint(new(outX+3,outY+2));imageCanvas.FinishRegionDrag();imageCanvas.ReleaseMouseCapture();
            Check(redone.X==previousX+8 && redone.OutX==outX+3 && redone.OutY==outY+2,"Dragging a control handle changes the curve without moving its anchor");
            var current=imageCanvas.DisplayedRegions.Single(r=>r.Region.Id==regionId);var contour=current.Region.Contours[0];int count=contour.Vertices.Count;
            var a=contour.Vertices[0];var b=contour.Vertices[1];
            var world=new Point(current.Bounds.X+(a.X+3*a.OutX+3*b.InX+b.X)/8,current.Bounds.Y+(a.Y+3*a.OutY+3*b.InY+b.Y)/8);
            var centerPoint=imageCanvas.ViewCenter;var screen=new Point((world.X-centerPoint.X)*imageCanvas.Zoom+imageCanvas.ActualWidth/2,(world.Y-centerPoint.Y)*imageCanvas.Zoom+imageCanvas.ActualHeight/2);
            Check(imageCanvas.InsertVertex(current,screen) && contour.Vertices.Count==count+1,"Explicit subdivision inserts a vertex on the cubic");
            var key=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(imageCanvas),0,System.Windows.Input.Key.Delete){RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent};imageCanvas.RaiseEvent(key);
            Check(contour.Vertices.Count==count,"Delete removes the selected inserted vertex through the canvas key handler");
            source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            var manual=new BezierRegion{LayerId=source.Id,Prompt="manual badge",CacheKey="manual:"+source.Fingerprint,SourceFingerprint=source.Fingerprint,Threshold=document.Threshold,
                Contours=[new(){Vertices=[new(){X=80,Y=180,InX=80,InY=180,OutX=80,OutY=180},new(){X=145,Y=180,InX=145,InY=180,OutX=145,OutY=180},new(){X=145,Y=225,InX=145,InY=225,OutX=145,OutY=225},new(){X=80,Y=225,InX=80,InY=225,OutX=80,OutY=225}]}]};
            imageCanvas.BeginRegion(new(manual,new(source.Left,source.Top,source.Width,source.Height),worker.Asset(source.Image)));imageCanvas.CompleteRegion();
            Check(document.SourceRegions.Contains(manual) && LayerPromptLists(source).Single().Prompts.Contains("manual badge"),"Completing a drawn region creates its geometry and prompt together");
            document.Layers.First(l=>l.Id!=source.Id).Cut=false;
            MarkEdited(true);await ProcessDocument();
            Check(document!.Outputs.All(c=>c.Region!=null),"Every processed part, including remainder, has output geometry");
            var badge=document.Outputs.Single(c=>c.Prompt=="manual badge");
            Check(badge.Region!.SourceRegionId==manual.Id && badge.Region.TransferredSpans.Count>0,"Output preserves authored curve spans and their source region identity");
            Check(imageCanvas.DisplayedRegions.Count==0 && imageCanvas.ActiveRegionId==null,"Output canvas has no region overlays or selection");
            Check(regionToggle.Visibility==Visibility.Collapsed && regionPoints.Visibility==Visibility.Collapsed && recalculateAllRegionsButton!.Visibility==Visibility.Collapsed && bezierCurveSettingsButton.Visibility==Visibility.Collapsed,
                "Output hides all region toolbar controls");
            Check(inspectorRegions==null && editDomain==null && regionDetails==null,"Output inspector has no region picker or geometry editing controls");
            Check(!imageCanvas.DeleteRegionSelection() && !imageCanvas.DeleteSelectedLoop(),"Output cannot delete hidden geometry");
            Check(badge.OutlineData!=null,"Processing eagerly prepares bicubic antialiased output");
            SelectLayerRow(badge);regionPoints.IsChecked=true;UpdatePreview();imageCanvas.FitSelection(new(source.Left,source.Top,source.Width,source.Height));await Capture("output-regions");
            Check(imageCanvas.DisplayedRegions.Count==0,"Selecting output and enabling points cannot reveal curves");
            SetMode("Source");SelectLayerRow(source);UpdatePreview();
            var dragRegion=imageCanvas.DisplayedRegions.First(r=>!r.Region.IsAlpha);
            var dragPoint=dragRegion.Region.Contours[0].Vertices[0];var dragStart=new Point(dragPoint.X,dragPoint.Y);
            imageCanvas.SelectRegion(dragRegion.Region.Id);imageCanvas.BeginDrag(dragPoint,"anchor");imageCanvas.MoveRegionPoint(new(dragStart.X+1,dragStart.Y+1));
            SetMode("Output");imageCanvas.MoveRegionPoint(new(dragStart.X+10,dragStart.Y+10));imageCanvas.FinishRegionDrag();
            Check(dragPoint.X==dragStart.X && dragPoint.Y==dragStart.Y && imageCanvas.SelectedVertex==null && !imageCanvas.IsMouseCaptured,
                "Switching to Output cancels an active source drag and clears its handles");
            var save=Path.Combine(directory,"ui-roundtrip.cuttr");await SaveTo(save);await OpenPath(save);
            Check(document!.SourceRegions.Any(r=>r.Id==manual.Id) && document.Outputs.Any(r=>r.Region?.SourceRegionId==manual.Id),"Portable save/reload preserves editable source regions and output curve provenance");
            SetMode("Source");source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            regionToggle.IsChecked=false;UpdateCanvasRegions();Check(imageCanvas.DisplayedRegions.Count==0,"Regions toggle hides all region artwork");
            regionToggle.IsChecked=true;UpdateCanvasRegions();
            SetMode("Output");Check(layerPromptRows.Children.Count==0,"Output is inspect-only and cannot edit source prompts");
            var realPath=Path.Combine(directory,"real.cuttr");
            if(File.Exists(realPath))
            {
                await OpenPath(realPath);SetMode("Source");
                source=document!.Layers.Single(l=>l.Name=="head");SelectLayerRow(source);RefreshList();RefreshInspector();
                isolate.IsChecked=true;regionPoints.IsChecked=true;UpdatePreview();FitSelection();
                var hair=document.SourceRegions.Single(r=>r.LayerId==source.Id && r.Prompt=="hair");imageCanvas.SelectRegion(hair.Id);
                Check(imageCanvas.DisplayedRegions.Count>=5,"Real character loads all prompt regions from its geometry-rich portable project");await Capture("real-source");
                SetMode("Output");var cut=document.Outputs.First(c=>c.LayerId==source.Id && c.Prompt=="hair");SelectLayerRow(cut);RefreshList();RefreshInspector();UpdatePreview();FitSelection();
                Check(imageCanvas.DisplayedRegions.Count==0,"Isolated real hair output has no curves or vertices");await Capture("real-output");
            }
            await OpenPath(Path.Combine(directory,"source-islands.cuttr"));SetMode("Source");
            source=document!.Layers.First(l=>l.HasPixels);SelectLayerRow(source);RefreshList();RefreshInspector();
            isolate.IsChecked=true;regionToggle.IsChecked=true;regionPoints.IsChecked=true;UpdatePreview();FitSelection();
            var islands=LayerRegions(source).OrderBy(r=>r.IslandIndex).ToList();
            Check(islands.Count==2 && islands.All(r=>r.Prompt=="eyes" && r.IslandCount==2 && r.IslandKey?.Length==64),"One source prompt loads two independent islands before processing");
            Check(inspectorRegions!.Items.OfType<ListBoxItem>().Count(i=>i.Tag is BezierRegion r && islands.Contains(r))==2 &&
                islands.Select(r=>r.DisplayName).SequenceEqual(new[]{"eyes · image left","eyes · image right"}),"Inspector lists both source islands with spatial names");
            imageCanvas.SelectRegion(islands[0].Id);var pairSnapshot=CaptureSnapshot();
            await PreviewLayerPrompt("eyes");Check(imageCanvas.ActiveRegionId==islands[1].Id,"Prompt preview advances to the second region");
            await PreviewLayerPrompt("eyes");Check(imageCanvas.ActiveRegionId==islands[0].Id && pairSnapshot.SequenceEqual(CaptureSnapshot()),"Prompt preview cycles without changing saved geometry");
            var siblingGeometry=Json.Encode(islands[1]);var firstId=islands[0].Id;
            var point=islands[0].Contours[0].Vertices[0];imageCanvas.BeginDrag(point,"anchor");
            imageCanvas.MoveRegionPoint(new(point.X+2,point.Y));imageCanvas.FinishRegionDrag();imageCanvas.ReleaseMouseCapture();
            Check(islands[0].Edited && Json.Encode(islands[1])==siblingGeometry,"Dragging one source island leaves its sibling unchanged");
            Undo();source=document!.Layers.First(l=>l.HasPixels);SelectLayerRow(source);RefreshList();RefreshInspector();UpdatePreview();
            Check(!document.SourceRegions.Single(r=>r.Id==firstId).Edited,"Undo restores the independent source island edit");
            imageCanvas.SelectRegion(firstId);await Capture("source-prompt-islands");
            DeleteEditableRegion(firstId);
            Check(LayerRegions(source).Count()==1 && imageCanvas.DisplayedRegions.Count(r=>!r.Region.IsAlpha)==1,"Deleting one source match keeps the other selectable");
            Undo();
            var pairSave=Path.Combine(directory,"source-islands-roundtrip.cuttr");await SaveTo(pairSave);await OpenPath(pairSave);
            Check(document!.SourceRegions.Where(r=>r.LayerId==source.Id && !r.IsAlpha).All(r=>r.IslandKey!=null && r.IslandCount==2),"C# save/reload preserves source island metadata");
            File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"ui-report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
