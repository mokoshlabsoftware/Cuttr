using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunLayerMergeTest()
    {
        var folder=Path.Combine(App.Artifacts, "layer-merge-test");Directory.CreateDirectory(folder);
        var report=Path.Combine(folder,"report.json");File.Delete(report);var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var descendant in Walk(child))yield return descendant;}
        }
        FrameworkElement? MergeIcon(string id)
        {
            var row=layerList.Items.OfType<ListBoxItem>().Single(item=>item.Tag is CutLayer cut && cut.Id==id);
            layerList.ScrollIntoView(row);UpdateLayout();return Walk(row).OfType<FrameworkElement>().FirstOrDefault(item=>item.Uid=="MergedLayerIcon");
        }
        async Task Capture(string name)
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        async Task WaitForMerge(int expectedCount)
        {
            var deadline=DateTime.UtcNow.AddSeconds(30);
            while((busy || document?.Outputs.Count!=expectedCount) && DateTime.UtcNow<deadline)await Task.Delay(20);
            Check(!busy && document?.Outputs.Count==expectedCount,"Merge operation completes through the desktop worker");
        }
        try
        {
            await OpenPath(App.LegacyExample("example.cuttr"));outlinedPreview.IsChecked=false;SetMode("Output");await EnsureOutput();
            var siblings=document!.Outputs.GroupBy(c=>(c.LayerId,c.FolderId)).First(group=>group.Count()>=2).ToList();
            var selected=siblings[^1];var below=siblings[^2];int originalCount=document.Outputs.Count;
            SelectLayerRow(selected);
            Check(ReferenceEquals(LayerBelow(selected.Id),below) && CanMergeLayerDown(),"Selected Output cut resolves the immediate sibling below it");
            var context=LayerRowMenu(selected);
            var contextMerge=context.Items.OfType<MenuItem>().Single(item=>item.InputGestureText=="Ctrl+E");
            Check(L.InvariantText((string)contextMerge.Header)==L.InvariantText(L.Get("LMrgDn")),"Output row menu exposes Merge down with Ctrl+E");
            contextMerge.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await WaitForMerge(originalCount-1);
            var merged=document.Outputs.Single(c=>c.Id==selected.Id);
            Check(merged.MergedIds?.SequenceEqual([selected.Id,below.Id])==true && LayerBelow(merged.Id)?.Id==(siblings.Count>2?siblings[^3].Id:null),
                "Row-menu merge retains the selected identity at the lower stack position");
            var icon=MergeIcon(selected.Id);
            Check(icon!=null && Equals(icon.ToolTip,L.Get("LMrgIc")) && AutomationProperties.GetHelpText(icon)==L.Get("LMrgIc"),
                "Merged Output row shows an accessible merge-reapplication icon and tooltip");
            await Capture("merged-layer-icon");
            Undo();
            Check(document.Outputs.Count==originalCount && document.Outputs.Any(c=>c.Id==selected.Id) && document.Outputs.Any(c=>c.Id==below.Id),"Undo restores both original cuts");
            Check(MergeIcon(selected.Id)==null,"Undo removes the merged-layer icon");
            SelectLayerRow(document.Outputs.Single(c=>c.Id==selected.Id));
            Check(HandleLayerShortcut(Key.E,ModifierKeys.Control),"Ctrl+E is handled in Output");await WaitForMerge(originalCount-1);
            Check(document.Outputs.Single(c=>c.Id==selected.Id).MergedIds?.SequenceEqual([selected.Id,below.Id])==true,"Ctrl+E merges the selected cut down");
            await ProcessDocument();
            Check(document.Outputs.Single(c=>c.Id==selected.Id).MergedIds?.SequenceEqual([selected.Id,below.Id])==true && MergeIcon(selected.Id)!=null,
                "Recalculation reapplies the merge and retains its row icon");
            SetMode("Source");Check(!HandleLayerShortcut(Key.E,ModifierKeys.Control),"Ctrl+E remains available to other controls outside Output");
            File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(report,Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }

    public async Task RunLayerOrderTest()
    {
        var folder=Path.Combine(App.Artifacts, "layer-order-test");Directory.CreateDirectory(folder);
        var report=Path.Combine(folder,"report.json");File.Delete(report);var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);}
        try
        {
            await OpenPath(App.LegacyExample("example.cuttr"));outlinedPreview.IsChecked=false;SetMode("Output");await EnsureOutput();isolate.IsChecked=false;showMask=false;UpdatePreview();await imageCanvas.WaitForImagesAsync();UpdateLayout();
            var rows=layerList.Items.OfType<ListBoxItem>().Where(row=>row.Tag is CutLayer item && document!.Outputs.Any(c=>c.Id==item.Id && OutputIsVisible(c)))
                .GroupBy(row=>((CutLayer)row.Tag).LayerId).First(group=>group.Count()>=2).Take(2).ToArray();
            var target=(CutLayer)rows[0].Tag;var moving=(CutLayer)rows[1].Tag;
            layerList.ScrollIntoView(rows[0]);UpdateLayout();Check(rows[0].ActualHeight>0,"Drop target row is materialized");
            var drop=(DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,
                [new DataObject(LayerDragFormat,moving),DragDropKeyStates.None,DragDropEffects.Move,rows[0],new Point(20,rows[0].ActualHeight/4)],null)!;
            drop.RoutedEvent=DragDrop.DropEvent;rows[0].RaiseEvent(drop);await imageCanvas.WaitForImagesAsync();
            var reordered=document!.Outputs.Where(c=>c.LayerId==target.LayerId).Select(c=>c.Id).ToArray();
            Check(Array.IndexOf(reordered,moving.Id)==Array.IndexOf(reordered,target.Id)+1,"Drop above changes bottom-to-top document order");
            var canvas=imageCanvas.DisplayedItems.Select(item=>item.Id).ToArray();
            Check(Array.IndexOf(canvas,moving.Id)>Array.IndexOf(canvas,target.Id),"Canvas immediately uses reordered stacking");
            await ProcessDocument();
            Check(document.Outputs.Where(c=>c.LayerId==target.LayerId).Select(c=>c.Id).SequenceEqual(reordered),"Recalculation preserves stacking");
            var path=Path.Combine(folder,"ordered.cuttr");await SaveTo(path);await OpenPath(path);
            Check(document.Outputs.Where(c=>c.LayerId==target.LayerId).Select(c=>c.Id).SequenceEqual(reordered),"Save and reload preserve stacking");
            var psd=Path.Combine(folder,"ordered.psd");await ExportTo(psd);Check(File.Exists(psd),"PSD export accepts reordered output");
            File.WriteAllText(report,Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(report,Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }

    public async Task RunLayersTest()
    {
        var folder=Path.Combine(App.Artifacts, "layers-test");Directory.CreateDirectory(folder);
        File.Delete(Path.Combine(folder,"report.json"));var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);File.WriteAllLines(Path.Combine(folder,"steps.log"),checks);}
        IEnumerable<DependencyObject> Walk(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var descendant in Walk(child))yield return descendant;}
        }
        async Task Capture(string name)
        {
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        try
        {
            await OpenPath(App.LegacyExample("example.cuttr"));SetMode("Source");
            Check(focusOnIsolate.IsChecked==true && Equals(focusOnIsolate.ToolTip,L.Get("FIsTip")) && AutomationProperties.GetHelpText(focusOnIsolate)==L.Get("FIsTip"),"Focus-on-isolate icon is enabled by default and explains its behavior");
            Check(layerDock=="Floating" && floatingPanels.Children.Contains(layersPanel),"Layers starts as a separate floating panel");
            UpdateLayout();
            Check(Math.Abs(layersPanel.Width-CompactLayerListWidth*FoldedLayerListScale)<.1 && Equals(layerPromptsToggle?.Content,"→"),
                "Folded Layers starts fifty percent wider and uses a right-arrow button");
            layerPromptsToggle!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));UpdateLayout();
            Check(layerPromptsOpen && Math.Abs(layersPanel.Width-(CompactLayerListWidth+280))<.1 && Equals(layerPromptsToggle.Content,"←"),
                "Expanded prompts compact the layer list and use a left-arrow button");
            layerPromptsToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));UpdateLayout();
            var x=Canvas.GetLeft(layersPanel);
            var handle=Walk(layersPanel).OfType<Thumb>().First(t=>AutomationProperties.GetName(t)=="Drag Layers panel");
            handle.RaiseEvent(new DragDeltaEventArgs(45,20){RoutedEvent=Thumb.DragDeltaEvent});
            Check(Canvas.GetLeft(layersPanel)>x,"Copied drag-handle event moves the panel");
            ResizeLayerPanel(60,40);Check(Math.Abs(layersPanel.Width-307.5)<.1,"Floating panel resizes at the pointer while folded");
            DockLayers("Inspector");UpdateLayout();Check(layersTab?.Content==layersPanel && inspectorTabs.Items.Count==3,"Layers docks as an additional Inspector tab");
            var inspectorTop=inspectorTabs.TranslatePoint(new Point(),(UIElement)Content);
            Check(Math.Abs(inspectorTop.Y-124)<1 && Math.Abs(inspectorTabs.ActualHeight-panelWorkspace.ActualHeight)<1,"Inspector starts below the canvas controls and matches the workspace height");
            await Capture("docked");
            DockLayers("Left");Check(panelWorkspace.Children.Contains(layersPanel) && Math.Abs(panelWorkspace.ColumnDefinitions[0].Width.Value-307.5)<.1,"Layers docks at the left edge");
            DockLayers("Floating");ToggleLayersPanel();Check(layersPanel.Visibility==Visibility.Collapsed,"Layers can be hidden");ToggleLayersPanel();Check(layersPanel.Visibility==Visibility.Visible,"Upper Layers button restores panel");
            var source=document!.Layers.First(l=>l.Name=="latex");
            await imageCanvas.WaitForImagesAsync();imageCanvas.Fit();imageCanvas.PanBy(180,90);var unfocusedCenter=imageCanvas.ViewCenter;focusOnIsolate.IsChecked=false;IsolateLayerRow(source);
            Check(imageCanvas.ViewCenter==unfocusedCenter,"Disabled focus-on-isolate preserves the current canvas framing");
            IsolateLayerRow(source);imageCanvas.PanBy(180,90);unfocusedCenter=imageCanvas.ViewCenter;focusOnIsolate.IsChecked=true;IsolateLayerRow(source);
            Check(imageCanvas.ViewCenter!=unfocusedCenter,"Enabled focus-on-isolate fits the isolated layer in view");isolate.IsChecked=false;RefreshList();UpdateLayout();
            var eye=Walk(layerList).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="Hide latex");eye.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            UpdateLayout();Check(!source.Visible && Walk(layerList).OfType<Button>().Any(b=>AutomationProperties.GetName(b)=="Show latex" && Equals(b.Content,false)),"Eye hides a layer and changes to the slashed-eye state");
            eye=Walk(layerList).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="Show latex");eye.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Check(source.Visible,"Slashed eye restores the layer");
            SelectLayerRow(source);var custom=CreateLayerFolder()!;custom.Name="Outfits";
            var destination=layerList.Items.OfType<ListBoxItem>().Single(i=>ReferenceEquals(i.Tag,custom));
            var drop=(DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,[new DataObject(LayerDragFormat,source),DragDropKeyStates.None,DragDropEffects.Move,destination,new Point(20,20)],null)!;
            drop.RoutedEvent=DragDrop.DropEvent;destination.RaiseEvent(drop);
            Check(source.FolderId==custom.Id,"Actual folder drop handler moves a source layer");
            await SetFolderVisible(custom,false);Check(source.Visible && !LayerIsVisible(source),"Folder eye preserves the child's own visibility");
            await SetFolderVisible(custom,true);Check(LayerIsVisible(source),"Showing a folder restores its visible child");
            selectedFolderId=custom.Id;await RemoveLayerFolder();Check(source.FolderId==null && document.Layers.Count==5,"Removing a folder keeps every protected source layer");
            ToggleLayerPrompts();SetMode("Output");await EnsureOutput();
            Check(!layerPromptsOpen && layerPromptsToggle.Visibility==Visibility.Collapsed && layerPromptsPane.Visibility==Visibility.Collapsed && Math.Abs(layersPanel.Width-307.5)<.1,
                "Output forces the folded wider Layers layout and hides its prompt toggle");
            UpdateLayout();int expandedRows=layerList.Items.Count;
            var openFolder=Walk(layerList).OfType<Button>().First(b=>b.Content is Controls.SheetIcon {Kind:"openFolder"});openFolder.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));UpdateLayout();
            Check(layerList.Items.Count<expandedRows && Walk(layerList).OfType<Button>().Any(b=>b.Content is Controls.SheetIcon {Kind:"folder"}),"Clicking the open folder icon hides its contents and shows the closed icon");
            var closedFolder=Walk(layerList).OfType<Button>().First(b=>b.Content is Controls.SheetIcon {Kind:"folder"});closedFolder.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));UpdateLayout();
            Check(layerList.Items.Count==expandedRows && Walk(layerList).OfType<Button>().Any(b=>b.Content is Controls.SheetIcon {Kind:"openFolder"}),"Clicking the closed folder icon restores its contents and shows the open icon");
            var reorderRows=layerList.Items.OfType<ListBoxItem>().Where(row=>row.Tag is CutLayer item && document.Outputs.Any(c=>c.Id==item.Id && OutputIsVisible(c)))
                .GroupBy(row=>((CutLayer)row.Tag).LayerId).First(group=>group.Count()>=2).Take(2).ToArray();
            var stackTarget=(CutLayer)reorderRows[0].Tag;var stackMoving=(CutLayer)reorderRows[1].Tag;
            layerList.ScrollIntoView(reorderRows[0]);UpdateLayout();
            var reorderDrop=(DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,null,
                [new DataObject(LayerDragFormat,stackMoving),DragDropKeyStates.None,DragDropEffects.Move,reorderRows[0],new Point(20,reorderRows[0].ActualHeight/4)],null)!;
            reorderDrop.RoutedEvent=DragDrop.DropEvent;reorderRows[0].RaiseEvent(reorderDrop);await imageCanvas.WaitForImagesAsync();
            var reorderedIds=document.Outputs.Where(c=>c.LayerId==stackTarget.LayerId).Select(c=>c.Id).ToArray();
            Check(Array.IndexOf(reorderedIds,stackMoving.Id)==Array.IndexOf(reorderedIds,stackTarget.Id)+1,
                "Dropping a cut above another row moves it above that cut in raster order");
            var canvasOrder=imageCanvas.DisplayedItems.Select(item=>item.Id).ToArray();
            Check(Array.IndexOf(canvasOrder,stackMoving.Id)>Array.IndexOf(canvasOrder,stackTarget.Id),
                "Reordered Layers rows immediately change Output canvas stacking");
            var cut=document.Outputs.First();SelectLayerRow(cut);var parts=CreateLayerFolder()!;parts.Name="Hands and arms";
            await MoveLayerTo(cut,parts);Check(document.Results.Single(r=>r.Id==cut.Id).FolderId==parts.Id,"Output folder membership updates the selection result too");
            await SetFolderVisible(parts,false);Check(cut.Visible && !OutputIsVisible(cut),"Output folder hide preserves child eye settings");
            IsolateLayerRow(cut);Check(OutputInIsolation(cut) && !parts.Visible,"Diamond isolation previews a cut without changing hidden folder settings");isolate.IsChecked=false;
            await SetFolderVisible(parts,true);
            document.Layers.Single(l=>l.Id==cut.LayerId).OutputVisible=false;Check(!OutputIsVisible(cut),"Character folder visibility also controls its nested cuts");document.Layers.Single(l=>l.Id==cut.LayerId).OutputVisible=true;
            await ProcessDocument();Check(document.Outputs.Single(c=>c.Id==cut.Id).FolderId==parts.Id && document.Metrics?.Generated==0,"Reprocessing preserves folder organization and reuses masks");
            Check(document.Outputs.Where(c=>c.LayerId==stackTarget.LayerId).Select(c=>c.Id).SequenceEqual(reorderedIds),"Reprocessing preserves cut stacking order");
            Check(document.Outputs.Where(c=>!c.IsUnlabeled).All(c=>c.RawMask!=null) && document.Metrics!.RemovedPixels>0,"Separated output retains raw masks and reports removed overlap through the worker protocol");
            // The layer list virtualizes rows; materialize a separated cut before
            // asserting its rendered caption, including deferred localization bindings.
            var separatedRow=layerList.Items.OfType<ListBoxItem>().FirstOrDefault(i=>i.Tag is CutLayer{Status:"Ready",RemovedPixels:>0});
            if(separatedRow!=null)layerList.ScrollIntoView(separatedRow);
            UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            Check(Walk(layerList).OfType<TextBlock>().Any(t=>t.Text.StartsWith("Separated · Mask")),"Layers distinguishes separated cuts from original mask detections");
            await SaveTo(Path.Combine(folder,"folders.cuttr"));await OpenPath(Path.Combine(folder,"folders.cuttr"));
            Check(document.LayerFolders.Single().Name=="Hands and arms" && document.Outputs.Single(c=>c.Id==cut.Id).FolderId==parts.Id,"Portable project reload preserves folders and membership");
            Check(document.Outputs.Where(c=>c.LayerId==stackTarget.LayerId).Select(c=>c.Id).SequenceEqual(reorderedIds),"Portable project reload preserves cut stacking order");
            Check(document.Outputs.Where(c=>!c.IsUnlabeled).All(c=>c.RawMask!=null && File.Exists(worker.Asset(c.RawMask))) && document.Results.Any(r=>r.RemovedPixels>0),"Application save and reload preserve raw masks and separation counts");
            await ExportTo(Path.Combine(folder,"folders.psd"));Check(File.Exists(Path.Combine(folder,"folders.psd")),"Application exports organized output folders to PSD");
            SetMode("Output");foreach(var layer in document.Layers.Where(l=>l.Id!=cut.LayerId))collapsedGroups.Add(layer.Id);
            selectedLayerId=cut.LayerId;selectedOutputId=cut.Id;isolate.IsChecked=true;RefreshList();UpdatePreview();FitSelection();
            await imageCanvas.WaitForImagesAsync();
            Check(imageCanvas.SelectionOutlineCount==0,"Isolated cut omits the redundant selection outline");
            UpdateLayout();
            Check(Walk(layerList).OfType<Button>().Any(b=>Equals(b.ToolTip,"Expand or collapse folder") &&
                b.Content is Controls.SheetIcon {Kind:"right" or "down"}),"Folders use the accordion fold glyph");
            layerFloatX=16;layerFloatY=16;DockLayers("Floating");await Capture("floating-output");
            File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(folder,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
