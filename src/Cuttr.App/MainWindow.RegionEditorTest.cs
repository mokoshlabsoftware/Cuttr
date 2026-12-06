using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunRegionEditorTest()
    {
        var directory=Path.Combine(App.Artifacts, "region-editor");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);File.WriteAllLines(Path.Combine(directory,"steps.log"),checks);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var descendant in Walk(child))yield return descendant;}
        }
        Button DeleteButton(string id)=>((Grid)inspectorRegions!.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==id).Content).Children.OfType<Button>().Single();
        async Task Capture(string name)
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(directory,name+".png"));encoder.Save(output);
        }
        try
        {
            await OpenPath(Path.Combine(App.Artifacts, "regions","fixture.cuttr"));SetMode("Source");
            var source=document!.Layers.First(l=>l.HasPixels);var sourceId=source.Id;
            SelectLayerRow(source);RefreshList();RefreshInspector();
            await CreateLayerRegions();
            Check(inspectorTabs.Items.OfType<TabItem>().Any(tab=>ReferenceEquals(tab,curveEditorTab) && L.InvariantText(tab.Header.ToString()!)=="Edit curves"),"Edit Curves is a dedicated tab beside Inspector");
            Check(editDomain?.Items.Count==3,"Edit Curves offers exactly three edit domains");
            Check(regionDetails!=null && !regionDetails.Children.OfType<ListBox>().Any(),"Edit Curves omits the numbered vertex and edge picker");
            Check(curveEditor.Children.OfType<WrapPanel>().SelectMany(panel=>panel.Children.OfType<Button>()).Any(button=>L.InvariantText(button.Content.ToString()!)=="New region"),"Edit Curves exposes manual region creation");
            Check(inspector.Children.OfType<Expander>().Any(e=>L.InvariantText(e.Header.ToString()!)=="Prompt lists"),"Prompt list editor is also in the inspector");
            Check(inspector.Children.OfType<Expander>().Any(e=>L.InvariantText(e.Header.ToString()!)=="All created regions") &&
                !curveEditor.Children.OfType<Expander>().Any(e=>L.InvariantText(e.Header.ToString()!)=="All created regions"),"All created regions lives in Inspector instead of Edit Curves");
            Check(((Border)inspectorTab.Content).Background==B("PanelBrush") && ((Border)curveEditorTab.Content).Background==B("PanelBrush"),
                "Inspector and Edit Curves each paint a complete panel background");
            Check(regionDetails!.Children.OfType<Expander>().Select(item=>item.Content).OfType<StackPanel>()
                .SelectMany(item=>item.Children.OfType<WrapPanel>()).SelectMany(item=>item.Children.OfType<Button>())
                .Any(button=>L.InvariantText(button.Content?.ToString()??"")=="Make options global"),
                "Edit Curves exposes selected-region options and an explicit global promotion action");
            bezierCurveSettingsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));UpdateLayout();
            Check(bezierCurveSettingsPopup.IsOpen && bezierCurveSettingsPopup.Child is Border,
                "Toolbar exposes Bezier curve options beside region acquisition settings");
            bezierCurveSettingsPopup.IsOpen=false;
            Check(inspectorRegions!.Items.OfType<ListBoxItem>().Any(i=>i.Tag is BezierRegion{IsUnlabeled:true}),"Inspector lists unlabeled regions");
            var coloredRegion=inspectorRegions.Items.OfType<ListBoxItem>().First(i=>i.Tag is BezierRegion r && !EmptyPromptRegion(r));
            Check(coloredRegion.Uid=="PromptRegion" && ReferenceEquals(((Grid)coloredRegion.Content).Children.OfType<TextBlock>().Single().Foreground,B("PromptBrush")),
                "Region tags use the editable prompt color");
            var emptyRegion=new BezierRegion{LayerId=source.Id,Prompt="empty prompt"};document.SourceRegions.Add(emptyRegion);RefreshInspector();
            var emptyTag=inspectorRegions!.Items.OfType<ListBoxItem>().Single(i=>ReferenceEquals(i.Tag,emptyRegion));
            Check(emptyTag.Uid=="EmptyPromptRegion" && ReferenceEquals(((Grid)emptyTag.Content).Children.OfType<TextBlock>().Single().Foreground,B("EmptyPromptBrush")),
                "Empty prompt tags use the derived darker prompt color");
            document.SourceRegions.Remove(emptyRegion);RefreshInspector();
            var prompt=document.SourceRegions.First(r=>r.LayerId==source.Id && !r.IsAlpha && r.Prompt.Contains("eye"));var regionId=prompt.Id;
            inspectorRegions.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==regionId);
            Check(imageCanvas.ActiveRegionId==regionId && !inspectParts,"Inspector selects source prompt geometry");
            imageCanvas.Fit();var overviewZoom=imageCanvas.Zoom;
            var regionTag=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==regionId);
            regionTag.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=Control.MouseDoubleClickEvent,Source=regionTag});
            Check(imageCanvas.ActiveRegionId==regionId && imageCanvas.Zoom>overviewZoom,"Double-clicking a region tag selects and zooms to its curve bounds");
            imageCanvas.SetEditDomain(RegionEditDomain.Curves);var vertex=prompt.Contours[0].Vertices[0];var count=prompt.Contours[0].Vertices.Count;
            imageCanvas.SelectElement(vertex);Check(imageCanvas.SelectedCurve==vertex && imageCanvas.CurveEnd!=null,"Curve mode selects an edge and both control handles");
            Check(imageCanvas.DeleteRegionSelection() && prompt.Contours[0].Vertices.Count==count-1,"Deleting a curve reconnects its closed contour");
            Undo();Check(document!.SourceRegions.Single(r=>r.Id==regionId).Contours[0].Vertices.Count==count,"Undo restores deleted curve geometry");
            source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            prompt=document.SourceRegions.Single(r=>r.Id==regionId);imageCanvas.SelectRegion(regionId);imageCanvas.SetEditDomain(RegionEditDomain.Curves);
            var bulkEdges=prompt.Contours[0].Vertices.Take(2).ToArray();imageCanvas.SelectElements(bulkEdges);
            Check(imageCanvas.SelectedCurves.Count==2 && imageCanvas.SplitSelectedCurves() && prompt.Contours[0].Vertices.Count==count+2,"Multiple selected edges split in one geometry edit");
            Undo();source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            prompt=document.SourceRegions.Single(r=>r.Id==regionId);imageCanvas.SelectRegion(regionId);imageCanvas.SetEditDomain(RegionEditDomain.Vertices);
            var bulkVertices=prompt.Contours[0].Vertices.Take(2).ToArray();imageCanvas.SelectElements(bulkVertices);
            Check(imageCanvas.SelectedVertices.Count==2 && imageCanvas.CanDeleteRegionSelection && imageCanvas.DeleteRegionSelection() && prompt.Contours[0].Vertices.Count==count-2,"Multiple selected vertices delete in one geometry edit");
            Undo();source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            var part=document.PartRegions.First(r=>r.LayerId==sourceId && r.IsUnlabeled);var partId=part.Id;
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==partId);
            Check(inspectParts && imageCanvas.ActiveRegionId==partId,"Inspector switches to unlabeled ownership geometry");
            imageCanvas.SetEditDomain(RegionEditDomain.Regions);imageCanvas.SelectLoop(part.Contours[0]);
            int loopCount=part.Contours.Count;
            Check(loopCount>1 && imageCanvas.DeleteSelectedLoop() && part.Contours.Count<loopCount && part.Contours.Count>0,"Deleting an island retains other closed loops");
            Undo();
            source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            part=document.PartRegions.Single(r=>r.Id==partId);
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==partId);
            imageCanvas.SetEditDomain(RegionEditDomain.Vertices);
            Check(DeleteButton(partId).IsEnabled,"Region list has a delete button even in Verts mode");
            DeleteButton(partId).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(part.Deleted && !imageCanvas.DisplayedRegions.Any(i=>i.Region.Id==partId),"Deleting a whole region hides it and retains a tombstone");
            Check(inspectorRegions!.Items.OfType<ListBoxItem>().All(i=>i.Tag is not BezierRegion r || r.Id!=partId),"Deleted region disappears from the list immediately");
            Undo();Check(document!.PartRegions.Single(r=>r.Id==partId).Deleted==false,"Undo restores deleted unlabeled region");
            source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            imageCanvas.SetEditDomain(RegionEditDomain.Curves);
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==regionId);
            inspectorRegions.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(this),0,System.Windows.Input.Key.Delete){RoutedEvent=UIElement.PreviewKeyDownEvent});
            Check(document.SourceRegions.Single(r=>r.Id==regionId).Deleted,"Delete key on the region list deletes the whole selected region in Curves mode");
            Check(imageCanvas.ActiveRegionId!=regionId && inspectorRegions.SelectedItem!=null,"Deletion selects a remaining list item");
            Undo();source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            var pending=new TaskCompletionSource();var running=RunBusy("Testing region list during calculation",_=>pending.Task,allowEditing:true);
            Check(!DeleteButton(partId).IsEnabled,"List deletion is disabled during calculation while navigation stays available");
            DeleteEditableRegion(partId);Check(!document.PartRegions.Single(r=>r.Id==partId).Deleted,"Deletion guard protects in-flight geometry");
            pending.SetResult();await running;Check(DeleteButton(partId).IsEnabled,"List deletion re-enables after calculation");
            var parts=document.PartRegions.Where(r=>r.LayerId==sourceId).ToList();var flags=parts.Select(r=>r.Deleted).ToArray();
            foreach(var candidate in parts)candidate.Deleted=candidate.Id!=partId;
            RefreshInspector();Check(DeleteButton(partId).IsEnabled,"Last remaining ownership region can be deleted from the list");
            DeleteEditableRegion(partId);Check(document.PartRegions.Single(r=>r.Id==partId).Deleted,"Deleting the last ownership region leaves an empty editable region set");
            for(int i=0;i<parts.Count;i++)parts[i].Deleted=flags[i];RefreshInspector();
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==regionId);
            var raw=document.SourceRegions.Single(r=>r.Id==regionId).RawMask!;var evidence=File.ReadAllBytes(worker.Asset(raw));
            var globalTolerance=document.CurveTolerance;var globalSpan=document.CurveMaxSpan;
            await RefitSelectedRegion(regionId,.5,32);
            var refitted=document!.SourceRegions.Single(r=>r.Id==regionId);
            Check(refitted.CurveTolerance==.5 && refitted.CurveMaxSpan==32 && document.CurveTolerance==globalTolerance && document.CurveMaxSpan==globalSpan &&
                imageCanvas.ActiveRegionId==regionId,"Refit settings stay with the selected region and selection survives recalculation");
            Check(evidence.SequenceEqual(File.ReadAllBytes(worker.Asset(raw))),"Refit retains exact original SAM mask bytes");
            imageCanvas.SetEditDomain(RegionEditDomain.Vertices);var fitted=document.SourceRegions.Single(r=>r.Id==regionId);
            imageCanvas.SelectElement(fitted.Contours[0].Vertices[0]);
            Check(imageCanvas.DeleteRegionSelection(),"Geometry remains editable after asynchronous refit");
            Undo();
            source=document!.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            var saved=Path.Combine(directory,"roundtrip.cuttr");await SaveTo(saved);await OpenPath(saved);
            Check(document!.PartRegions.Any(r=>r.Id==partId) && document.SourceRegions.Single(r=>r.Id==regionId).CurveTolerance==.5,
                "Portable project retains part regions and per-region fitting settings");
            SetMode("Source");source=document.Layers.Single(l=>l.Id==sourceId);SelectLayerRow(source);RefreshList();RefreshInspector();
            imageCanvas.SetEditDomain(RegionEditDomain.Curves);
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==regionId);
            imageCanvas.SelectElement(document.SourceRegions.Single(r=>r.Id==regionId).Contours[0].Vertices[0]);
            inspectorTabs.SelectedItem=curveEditorTab;
            isolate.IsChecked=true;UpdatePreview();FitSelection();await Capture("inspector-curves");
            inspectorTabs.SelectedItem=inspectorTab;await Capture("inspector-regions");
            inspectorTabs.SelectedItem=curveEditorTab;
            imageCanvas.SetEditDomain(RegionEditDomain.Regions);
            inspectorRegions!.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().Single(i=>i.Tag is BezierRegion r && r.Id==partId);
            inspectorRegions.ScrollIntoView(inspectorRegions.SelectedItem);await Capture("inspector-unlabeled");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
