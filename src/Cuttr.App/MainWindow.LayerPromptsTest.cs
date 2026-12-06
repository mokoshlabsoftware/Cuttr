using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunLayerPromptsTest()
    {
        var directory=Path.Combine(App.Artifacts, "layer-prompts-test");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);}
        IEnumerable<DependencyObject> Controls(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);yield return child;
                foreach(var nested in Controls(child))yield return nested;
            }
        }
        TextBox Input(DependencyObject panel){UpdateLayout();return Controls(panel).OfType<TextBox>().Single(t=>t.Tag is string);}
        Button CreateButton(){UpdateLayout();return Controls(layerPromptRows).OfType<Button>().Single(b=>Equals(b.Content,L.Get("EB6zWE")));}
        Button RegionsButton(DependencyObject panel){UpdateLayout();return Controls(panel).OfType<Button>().Single(b=>Equals(b.Content,L.Get("A2i7Px")));}
        Button ResolutionButton(DependencyObject panel){UpdateLayout();return Controls(panel).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==L.Get("SResNm"));}
        void RemovePrompt(string prompt)
        {
            UpdateLayout();
            Controls(layerPromptRows).OfType<Button>().Single(b=>b.Uid=="RemoveLayerPrompt" && AutomationProperties.GetName(b)==L.Concat(L.Get("DuljVM"),prompt))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        async Task CheckRegionsBlocked(string label)
        {
            Check(!RegionsButton(layerPromptRows).IsEnabled && !RegionsButton(inspector).IsEnabled,label+" disables Create all regions in both panels");
            var before=CaptureSnapshot();await CreateLayerRegions();
            Check(before.SequenceEqual(CaptureSnapshot()),label+" prevents region creation through the action itself");
        }
        string[] InspectorControls()
        {
            UpdateLayout();
            return Controls(inspector).OfType<FrameworkElement>().Where(c=>c is System.Windows.Controls.Button or Expander or ComboBox or TextBox)
                .Select(c=>c.GetType().Name+":"+System.Windows.Automation.AutomationProperties.GetName(c)+(c is Expander e?":"+e.Header:"")).ToArray();
        }
        async Task Edit(DependencyObject panel,string text)
        {
            if(ReferenceEquals(panel,layerPromptRows) && Input(panel).Visibility==Visibility.Collapsed)
                Controls(panel).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==L.Get("LPtEdt"))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var input=Input(panel);Check(!input.IsReadOnly && input.IsEnabled,"Prompt editor accepts input in "+mode);
            input.Text=text;
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,0,input,null){RoutedEvent=Keyboard.LostKeyboardFocusEvent});
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        try
        {
            await OpenPath(Path.Combine(App.Root,"tests","fixtures","grouped.psd"));SetMode("Nodes");
            collapsedGroups.Clear();RefreshList();
            var layers=document!.Layers.Where(l=>l.HasPixels && l.Kind!="group").Take(2).ToArray();
            Check(layers.Length==2,"Fixture has two source layers");
            if(!layerPromptsOpen)ToggleLayerPrompts();DockLayers("Left");
            var ids=new List<string>();
            foreach(var source in layers)
            {
                SelectLayerRow(source);RefreshList();RefreshInspector();
                Check(CreateButton().IsVisible && CreateButton().IsEnabled,"Disconnected layer offers creation in Nodes: "+source.Name);
                if(ids.Count==0)
                {
                    var resolution=ResolutionButton(layerPromptRows);
                    Check(Equals(resolution.Content,L.Format("SResBt",1008,L.Get("SResSt"))) && resolution.Background==B("PanelBrush"),"Split region button shows the Standard resolution in a distinct section");
                    resolution.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check(resolution.ContextMenu.IsOpen && resolution.ContextMenu.Items.OfType<MenuItem>().Count()==5 &&
                        resolution.ContextMenu.Items.OfType<MenuItem>().Single(item=>item.IsChecked).Header!.Equals(L.Format("SResIt",1008,L.Get("SResSt"))),"Resolution section opens the five-choice enum popup");
                    resolution.ContextMenu.Items.OfType<MenuItem>().Single(item=>item.Header!.Equals(L.Format("SResIt",672,L.Get("SResFa")))).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Check(document.SamResolution==672 && document.OutputStale,"Choosing a resolution updates processing state");
                    resolution.ContextMenu.IsOpen=false;
                    SetSamResolution(1008);Check(document.SamResolution==1008,"Resolution can be changed again without restarting the app");
                }
                await CheckRegionsBlocked("Disconnected layer");
                CreateButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                ids.Add(LayerPromptLists(source).Single().Id);
                await CheckRegionsBlocked("Connected empty list");
                var input=Input(layerPromptRows);input.Text="eyes";
                Check(RegionsButton(layerPromptRows).IsEnabled,"Typing the first prompt immediately enables region creation");
                input.Text=" \r\n\t";
                Check(!RegionsButton(layerPromptRows).IsEnabled,"Clearing to whitespace immediately disables region creation");
                await Edit(layerPromptRows," \r\n\t");await CheckRegionsBlocked("Whitespace-only list");
                await Edit(layerPromptRows,"eyes\nmouth");
                Check(LayerPromptLists(source).Single().Text=="eyes\nmouth" && Input(inspector).Text=="eyes\nmouth","Layer edits update attached node and inspector in Nodes");
                Check(Input(layerPromptRows).Visibility==Visibility.Collapsed && Input(inspector).IsVisible &&
                    Controls(layerPromptRows).OfType<Button>().Where(b=>b.Uid=="LayerPrompt").Select(b=>((TextBlock)b.Content).Text).SequenceEqual(new[]{"eyes","mouth"}),
                    "Layers show separate ordered prompt buttons while the inspector keeps its multiline editor");
                Check(layerPromptHelp is {IsVisible:true} && !layerPromptHint.IsVisible && Equals(layerPromptHelp.ToolTip,L.Get("DShGNe")),
                    "Prompt-list explanation is available only from its hover help icon");
            }
            Check(ids.Distinct().Count()==2 && document.PromptLists.Count==2,"Different layers create independent prompt nodes");
            SetMode("Source");RefreshList();
            Check(recalculateAllRegionsButton is {IsVisible:true,IsEnabled:true},"Source toolbar offers mass region recalculation");
            Check(layers.All(layer=>LayerRegionFreshness(layer)==RegionFreshness.Missing),"Prompted layers report missing regions before their first calculation");
            var inspectedPart=new BezierRegion{LayerId=layers[1].Id,Prompt="eyes",PartId="outline-display-test",Contours=[new()]};
            document.PartRegions.Add(inspectedPart);SelectInspectorRegion(inspectedPart);
            Check(inspectParts && imageCanvas.ActiveRegionId==inspectedPart.Id,"Regression starts with an unexpanded ownership part selected");
            CalculationRequestOverride=(operation,request,token)=>
            {
                Check(operation=="create_editable_regions" && request.Layers.Where(layer=>layer.Cut).Select(layer=>layer.Id).ToHashSet().SetEquals(layers.Select(layer=>layer.Id)),
                    "Mass recalculation sends every prompted source layer in one request");
                var result=new Document{PartRegions=request.PartRegions};
                foreach(var layer in layers)
                    foreach(var prompt in LayerPromptLists(layer).SelectMany(node=>node.Prompts))
                        result.SourceRegions.Add(new(){LayerId=layer.Id,Prompt=prompt,CacheKey="test:"+prompt,SourceFingerprint=layer.Fingerprint,
                            Threshold=document!.Threshold,SamResolution=document.SamResolution,OutlineRadius=Preferences.Current.RegionOutline,Contours=[new()]});
                return Task.FromResult(result);
            };
            try{await RecalculateAllRegions();}finally{CalculationRequestOverride=null;}
            Check(!inspectParts && imageCanvas.DisplayedRegions.Count==2 && imageCanvas.DisplayedRegions.All(r=>r.Region.PartId==null),
                "Mass recalculation displays expanded source regions after inspecting an ownership part");
            SelectInspectorRegion(document.PartRegions.Single());
            CalculationRequestOverride=(operation,request,token)=>Task.FromResult(request);
            try{await CreateLayerRegions();}finally{CalculationRequestOverride=null;}
            Check(!inspectParts && imageCanvas.DisplayedRegions.Count==2 && imageCanvas.DisplayedRegions.All(r=>r.Region.PartId==null),
                "Layer recalculation displays expanded source regions after inspecting an ownership part");
            document.PartRegions.Clear();RefreshInspector();
            Check(layers.All(layer=>LayerRegionFreshness(layer)==RegionFreshness.Current),"Every recalculated layer reports current regions");
            document.SamResolution=672;RefreshList();
            Check(layers.All(layer=>LayerRegionFreshness(layer)==RegionFreshness.Stale),"Changing SAM resolution marks every affected layer stale");
            UpdateCanvasRegions();RefreshInspector();
            Check(LayerRegions(layers[1]).Count()==2 && imageCanvas.DisplayedRegions.Count==2 && inspectorRegions!.Items.Count==2,
                "Stale regions remain on the canvas and in the inspector after a resolution change");
            var savedRegion=LayerRegions(layers[1]).First();savedRegion.Contours.Add(new());
            CalculationRequestOverride=(_,_,_)=>throw new InvalidOperationException("Selecting a saved region must not recalculate it");
            try
            {
                UpdateLayout();
                Controls(layerPromptRows).OfType<Button>().Single(b=>b.Uid=="LayerPrompt" && b.Content is TextBlock label && label.Text==savedRegion.Prompt)
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            finally{CalculationRequestOverride=null;}
            Check(imageCanvas.ActiveRegionId==savedRegion.Id,"Selecting a stale multi-contour prompt uses its existing region");
            document.SamResolution=1008;document.SourceRegions.RemoveAll(region=>layers.Any(layer=>layer.Id==region.LayerId));RefreshList();
            CreateLayerPromptNode();graph.Connect(ids[0],layers[1].Id);
            Check(document.PromptLists.Count==2 && LayerPromptLists(layers[1]).Single().Id==ids[1],"Each layer retains exactly one attached list");
            await Edit(inspector,"source detail");
            await Edit(inspector,"");await CheckRegionsBlocked("Cleared Source inspector");
            await Edit(inspector,"source detail");
            Check(Input(layerPromptRows).Text=="source detail","Source inspector updates layer editor after mode switch");
            graph.Select(ids[0]); // A previous prompt-node selection must not replace the source inspector on entry.
            var sourceControls=InspectorControls();
            SetMode("Nodes");
            Check(graph.SelectedNode==layers[1].Id && LayerPromptSource()?.Id==layers[1].Id,"Entering Nodes retains the selected source layer despite an old prompt selection");
            Check(InspectorControls().SequenceEqual(sourceControls),"Source and Nodes expose the same inspector controls");
            Check(Controls(layerPromptRows).OfType<Button>().Any(b=>Equals(b.Content,L.Get("A2i7Px")) && b.IsVisible),"Create all regions remains visible in the layer compartment in Nodes");
            await Edit(layerPromptRows,"node detail\nsecond detail");
            Check(Input(inspector).Text=="node detail\nsecond detail","Nodes editor remains editable after switching back");
            Undo();Check(document!.PromptLists.Single(n=>n.Id==ids[1]).Text=="source detail","Undo restores the preceding prompt edit");
            Redo();Check(document!.PromptLists.Single(n=>n.Id==ids[1]).Text=="node detail\nsecond detail","Redo restores the Nodes edit");
            UpdateLayout();
            foreach(var panel in new DependencyObject[]{layerPromptRows,inspector})
                Check(Controls(panel).OfType<Button>().Count(b=>(Equals(b.Content,L.Get("EZhMYq")) || Equals(b.Content,L.Get("CicDca"))) && b.IsEnabled)==2,"Layer and source-node inspector expose enabled Load and Save");
            var first=graph.AddPrompt()!;var second=graph.AddPrompt()!;var third=graph.AddPrompt()!;
            Check(new[]{(first.X,first.Y),(second.X,second.Y),(third.X,third.Y)}.Distinct().Count()==3,"Repeated Add prompt list creates visibly offset nodes");
            SelectLayerRow(document!.Layers.Single(l=>l.Id==layers[1].Id));RefreshList();RefreshInspector();
            Check(graph.SelectedNode==layers[1].Id && Input(inspector).Text=="node detail\nsecond detail","Selecting a layer restores its full inspector after selecting a prompt node");
            var beforeRemovalRegions=Json.Encode(document.SourceRegions);var beforeRemovalSelection=imageCanvas.ActiveRegionId;
            RemovePrompt("node detail");
            Check(document.PromptLists.Single(n=>n.Id==ids[1]).Text=="second detail" && Input(inspector).Text=="second detail",
                "The right-side delete button removes only its prompt and updates the inspector");
            Check(Json.Encode(document.SourceRegions)==beforeRemovalRegions && imageCanvas.ActiveRegionId==beforeRemovalSelection,
                "Deleting a prompt leaves saved regions and canvas selection intact");
            Undo();Check(Input(inspector).Text=="node detail\nsecond detail","Undo restores a deleted prompt");
            Redo();Check(Input(inspector).Text=="second detail","Redo removes the same prompt again");
            RemovePrompt("second detail");
            Check(Input(layerPromptRows).IsVisible && Input(inspector).Text=="" && !RegionsButton(layerPromptRows).IsEnabled,
                "Deleting the last prompt opens the empty editor and disables region creation");
            Undo();Undo();
            graph.Arrange();UpdateLayout();await Dispatcher.Yield(DispatcherPriority.Render);
            var surface=(FrameworkElement)Content;var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(directory,"nodes-layer-prompts.png")))encoder.Save(file);
            var saved=Path.Combine(directory,"multiple-layers.cuttr");await SaveTo(saved);await OpenPath(saved);
            Check(ids.All(id=>document!.PromptLists.Any(n=>n.Id==id)) && ids.All(id=>document!.Connections.Count(c=>c.PromptListId==id)==1),"Save/reload preserves independent layer attachments");
            await OpenPath(Path.Combine(App.Artifacts, "regions","fixture.cuttr"));SetMode("Source");
            var regionSource=document!.Layers.First(l=>l.HasPixels && l.Kind!="group");SelectLayerRow(regionSource);RefreshList();UpdatePreview();RefreshInspector();
            Check(LayerRegionFreshness(regionSource)==RegionFreshness.Stale,"Legacy regions visibly report stale under the new outline setting");
            Check(imageCanvas.DisplayedRegions.Any(r=>!r.Region.IsAlpha) && LayerRegions(regionSource).Any() && LayerParts(regionSource).Any(),
                "Legacy regions and parts remain available under a different outline");
            var retained=Json.Encode(document.SourceRegions.Concat(document.PartRegions));
            var selectedRegion=LayerRegions(regionSource).First();imageCanvas.SelectRegion(selectedRegion.Id);
            var oldThreshold=document.Threshold;document.Threshold=.7;document.SamResolution=672;
            var oldPrompts=LayerPromptLists(regionSource).Single().Text;LayerPromptLists(regionSource).Single().Text="";
            UpdateCanvasRegions();RefreshInspector();
            Check(LayerRegionFreshness(regionSource)==RegionFreshness.Stale && imageCanvas.ActiveRegionId==selectedRegion.Id &&
                LayerRegions(regionSource).Contains(selectedRegion) && LayerParts(regionSource).Any() &&
                retained==Json.Encode(document.SourceRegions.Concat(document.PartRegions)),
                "Threshold, resolution and prompt removal preserve geometry, selection and stale status");
            var staleProject=Path.Combine(directory,"stale-regions.cuttr");await SaveTo(staleProject);await OpenPath(staleProject);SetMode("Source");
            regionSource=document!.Layers.Single(l=>l.Id==regionSource.Id);SelectLayerRow(regionSource);
            Check(LayerRegionFreshness(regionSource)==RegionFreshness.Stale && LayerRegions(regionSource).Any(),
                "Saving and reopening preserves stale regions even without prompts");
            document.Threshold=oldThreshold;document.SamResolution=1008;LayerPromptLists(regionSource).Single().Text=oldPrompts;
            Preferences.Current.RegionOutline=0;RefreshList();UpdatePreview();RefreshInspector();
            var region=imageCanvas.DisplayedRegions.First(r=>!r.Region.IsAlpha).Region;
            imageCanvas.SelectRegion(region.Id);var regionControls=InspectorControls();
            SetMode("Nodes");
            var nodeRegionControls=InspectorControls();
            Check(imageCanvas.ActiveRegionId==region.Id && nodeRegionControls.SequenceEqual(regionControls),"Switching to Nodes preserves selected region details and editing controls");
            var next=inspectorRegions!.Items.OfType<ListBoxItem>().First(i=>i.Tag is BezierRegion r && r.Id!=region.Id);
            inspectorRegions.SelectedItem=next;
            Check(imageCanvas.ActiveRegionId==((BezierRegion)next.Tag).Id,"Region selection remains functional in Nodes inspector");
            SetMode("Source");
            Check(imageCanvas.ActiveRegionId==((BezierRegion)next.Tag).Id && layerPromptsPane.IsVisible,"Returning to Source retains region selection and the open layer compartment");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
