using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private bool inspectParts,refreshingRegionSelection;
    private ListBox? inspectorRegions;
    private StackPanel? regionDetails;
    private ComboBox? editDomain;
    private Button? drawRegionButton;

    private IEnumerable<BezierRegion> LayerRegions(SourceLayer source) => document!.SourceRegions
        .Where(r=>r.LayerId==source.Id && !r.Deleted && !r.IsAlpha);

    private IEnumerable<BezierRegion> LayerParts(SourceLayer source) => document!.PartRegions
        .Where(r=>r.LayerId==source.Id && !r.Deleted);

    private void BuildRegionInspector(SourceLayer source)
    {
        inspector.Children.Add(BuildPromptListsEditor(source));
        if(LayerRegionFreshness(source)==RegionFreshness.Stale)
            inspector.Children.Add(Text(L.Get("RKeep1"),11,"WarningBrush"));

        curveEditor.Children.Clear();
        curveEditor.Children.Add(Text(source.Name,16));
        var canvasTools=new WrapPanel{Margin=new(0,8,0,10)};
        if(regionToggle.Parent is Panel oldRegionTools)oldRegionTools.Children.Remove(regionToggle);
        if(regionPoints.Parent is Panel oldPointTools)oldPointTools.Children.Remove(regionPoints);
        regionToggle.Visibility=regionPoints.Visibility=Visibility.Visible;
        regionToggle.Margin=new(0,0,10,4);regionPoints.Margin=new(0,0,10,4);
        canvasTools.Children.Add(regionToggle);canvasTools.Children.Add(regionPoints);
        drawRegionButton=Button(L.Get("CCqm6F"),BeginManualRegion,L.Get("AYMuNU"));
        drawRegionButton.Margin=new(0,0,4,4);
        drawRegionButton.IsEnabled=!busy && source.HasPixels && (EditingLayers || LayerPromptLists(source).Count==1);
        canvasTools.Children.Add(drawRegionButton);
        curveEditor.Children.Add(canvasTools);
        BuildRegionFittingEditor(curveEditor,source);
        var body=new StackPanel();
        if(EditingLayers && !source.IsInitialImage)
        {
            var outline=Button(L.Get("BlyEdt"),()=>EditLayerOutline(source),L.Get("BlyGeo"));
            outline.IsEnabled=!busy;
            body.Children.Add(outline);
            var filler=Button(L.Get("BlyFil"),()=>_=EditFillerOutline(source),L.Get("BlyDon"));
            filler.IsEnabled=!busy;
            body.Children.Add(filler);
        }
        var regionPicker=new StackPanel();
        editDomain=new ComboBox{Margin=new(0,4,0,6)};
        foreach(var label in new[]{L.Get("BTgxqk"),L.Get("CXvmd9"),L.Get("EDIEs3")})editDomain.Items.Add(L.With(new ComboBoxItem(),"Content",label));
        editDomain.SelectedIndex=(int)imageCanvas.EditDomain;
        Identify(editDomain,L.Get("BPFY2u"));body.Children.Add(editDomain);
        editDomain.SelectionChanged+=(_,_)=>
        {if(refreshingRegionSelection || editDomain.SelectedIndex<0)return;regionPoints.IsChecked=true;imageCanvas.SetEditDomain((RegionEditDomain)editDomain.SelectedIndex);UpdateCanvasRegions();RefreshRegionSelection();};
        inspectorRegions=new ListBox{MaxHeight=165,Padding=new(0,2,0,0),
            ItemsPanel=(ItemsPanelTemplate)FindResource("RegionTagsPanel"),
            ItemContainerStyle=(Style)FindResource("RegionTagStyle")};Identify(inspectorRegions,L.Get("Dz6xlo"));
        ScrollViewer.SetHorizontalScrollBarVisibility(inspectorRegions,ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(inspectorRegions,false);
        foreach(var region in LayerRegions(source).Concat(LayerParts(source)))
        {
            var label=region.PartId==null?L.Format("CgtEIo",region.DisplayName??region.Prompt):L.Format(region.IsUnlabeled?"BFAmvN":"CfQ5I4",region.DisplayName??region.Prompt);
            var empty=EmptyPromptRegion(region);
            var row=new Grid();row.ColumnDefinitions.Add(new(){Width=new(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var name=Text(region.PartId!=null && !region.IsUnlabeled?label:region.DisplayName??region.Prompt,12,empty?"EmptyPromptBrush":"PromptBrush");name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
            name.VerticalAlignment=VerticalAlignment.Center;L.Set(name,"ToolTip",L.Concat(label,empty?L.Get("REmpty"):""));row.Children.Add(name);
            var delete=Button("×",()=>DeleteEditableRegion(region.Id),L.Concat(L.Get("Cj1vH9"),": ",label));
            delete.Style=(Style)FindResource("RegionTagDeleteStyle");
            Identify(delete,L.Concat(L.Get("Cj1vH9"),": ",label));
            delete.IsEnabled=CanDeleteEditableRegion(region);Grid.SetColumn(delete,1);row.Children.Add(delete);
            System.Windows.Automation.AutomationProperties.SetAutomationId(delete,"DeleteRegion:"+region.Id);
            var tag=new ListBoxItem{Tag=region,Content=row,Uid=empty?"EmptyPromptRegion":"PromptRegion"};Identify(tag,label);
            if(empty)L.Set(tag,"AutomationHelp",L.Get("REmpty"));
            tag.MouseDoubleClick+=(_,e)=>
            {
                if(e.ChangedButton!=MouseButton.Left)return;
                DependencyObject? target=e.OriginalSource as DependencyObject;
                while(target!=null && !ReferenceEquals(target,tag))
                {if(target is Button)return;target=System.Windows.Media.VisualTreeHelper.GetParent(target);}
                SelectInspectorRegion(region,fit:true);e.Handled=true;
            };
            inspectorRegions.Items.Add(tag);
        }
        inspectorRegions.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Delete || Keyboard.Modifiers!=ModifierKeys.None || inspectorRegions.SelectedItem is not ListBoxItem{Tag:BezierRegion region})return;
            e.Handled=true;DeleteEditableRegion(region.Id);
        };
        regionPicker.Children.Add(inspectorRegions);
        inspectorRegions.SelectionChanged+=(_,_)=>
        {
            if(refreshingRegionSelection || inspectorRegions.SelectedItem is not ListBoxItem{Tag:BezierRegion region})return;
            SelectInspectorRegion(region);
        };
        inspector.Children.Add(L.With(new Expander{IsExpanded=true,Content=regionPicker,Foreground=B("TextBrush"),Margin=new(0,8,0,8)},"Header",L.Get("Dz6xlo")));
        regionDetails=new StackPanel{IsEnabled=!busy || curveRenderLayerId!=null,Margin=new(0,6,0,0)};body.Children.Add(regionDetails);
        curveEditor.Children.Add(body);
        RefreshRegionSelection();
    }

    private static bool EmptyPromptRegion(BezierRegion region)=>!region.Contours.Any(contour=>contour.Vertices.Count>=3);

    private FrameworkElement HelpIcon(string tooltip)
    {
        var icon=new Border{Child=new Controls.SheetIcon{Kind="help",Width=14,Height=14},Width=22,Height=22,Background=System.Windows.Media.Brushes.Transparent};
        icon.VerticalAlignment=VerticalAlignment.Center;icon.Cursor=Cursors.Help;icon.Focusable=true;
        var help=new ToolTip{Content=tooltip,PlacementTarget=icon};icon.ToolTip=help;
        icon.GotKeyboardFocus+=(_,_)=>help.IsOpen=true;icon.LostKeyboardFocus+=(_,_)=>help.IsOpen=false;
        AutomationProperties.SetName(icon,tooltip);AutomationProperties.SetHelpText(icon,tooltip);return icon;
    }

    private void SelectInspectorRegion(BezierRegion region,bool fit=false)
    {
        if(mode=="Output")return;
        inspectParts=region.PartId!=null;regionToggle.IsChecked=true;regionPoints.IsChecked=true;
        UpdateCanvasRegions();imageCanvas.SelectRegion(region.Id);
        if(fit)imageCanvas.FitRegion(region.Id);
        RefreshRegionSelection();
    }

    private void RefreshRegionSelection()
    {
        if(refreshingRegionSelection || regionDetails==null || inspectorRegions==null)return;
        refreshingRegionSelection=true;
        try
        {
            if(editDomain!=null)editDomain.SelectedIndex=(int)imageCanvas.EditDomain;
            inspectorRegions.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().FirstOrDefault(i=>i.Tag is BezierRegion r && r.Id==imageCanvas.ActiveRegionId);
            regionDetails.Children.Clear();
            var region=document?.SourceRegions.Concat(document.PartRegions).FirstOrDefault(r=>r.Id==imageCanvas.ActiveRegionId && !r.Deleted)
                ??document?.Layers.SelectMany(layer=>new[]{layer.LayerOutline,layer.FillerOutline}.Concat(layer.Reconstructions.SelectMany(p=>p.Effects).Select(f=>f.Shape)))
                    .FirstOrDefault(outline=>outline?.Id==imageCanvas.ActiveRegionId && outline!=null);
            if(region==null || !region.IsEditable){regionDetails.Children.Add(Text(L.Get("CMzrr8"),11,"MutedBrush"));return;}
            var vertices=region.Contours.SelectMany(c=>c.Vertices).ToList();
            regionDetails.Children.Add(Text(L.Format("EbEMht",region.Contours.Count,vertices.Count),11,"MutedBrush"));
            if(mode=="Output")return;
            if(imageCanvas.EditDomain==RegionEditDomain.Vertices)
            {
                var delete=Button(L.Get("RCur06"),()=>imageCanvas.DeleteRegionSelection());
                delete.IsEnabled=!InteractionBlocked && imageCanvas.CanDeleteRegionSelection;
                regionDetails.Children.Add(delete);
            }
            if(region.IsReconstructionShape)return;
            if(region.IsLayerOutline && document?.Layers.FirstOrDefault(l=>l.Id==region.LayerId) is {IsInitialImage:false} owner)
            {
                var simplify=Button(L.Get("SmAnch"),async ()=>await SimplifyLayerShape(owner,region));
                simplify.IsEnabled=!busy && vertices.Count>4;
                regionDetails.Children.Add(simplify);
            }
            if(region.IsFillerOutline){BuildFillerOptions(regionDetails,region);return;}
            if(region.IsLayerOutline){BuildOutlineEdgeActions(regionDetails,region);return;}
            BuildCurveFitting(regionDetails,region);
        }
        finally{refreshingRegionSelection=false;}
    }

    private void BuildCurveFitting(Panel panel,BezierRegion region)
    {
        var current=document!;
        var fitting=new StackPanel();
        var resolution=new ComboBox{MinWidth=150};
        foreach(var option in SamResolutions)
            resolution.Items.Add(L.With(new ComboBoxItem{Tag=option.Value},"Content",L.Format("SResIt",option.Value,L.Get(option.Label))));
        resolution.SelectedItem=resolution.Items.OfType<ComboBoxItem>().FirstOrDefault(item=>(int)item.Tag==region.SamResolution);
        bool canReacquire=region.PartId==null && !region.CacheKey.StartsWith("manual:",StringComparison.Ordinal);
        resolution.IsEnabled=canReacquire;AddBezierOptionRow(fitting,L.Get("SResNm"),resolution,L.Get(canReacquire?"BCrv14":"BCrv15"));
        var tolerance=new TextBox{Text=(region.CurveTolerance??current.CurveTolerance).ToString(CultureInfo.InvariantCulture),Width=92};Identify(tolerance,L.Get("BCrv02"));
        AddBezierOptionRow(fitting,L.Get("BCrv02"),tolerance,L.Get("BCrv03"));
        var span=new TextBox{Text=(region.CurveMaxSpan??current.CurveMaxSpan).ToString(CultureInfo.InvariantCulture),Width=92};Identify(span,L.Get("AB2OFi"));
        AddBezierOptionRow(fitting,L.Get("AB2OFi"),span,L.Get("BCrv11"));
        var split=L.With(new CheckBox{IsChecked=region.SplitIslands??current.SplitIslands,IsEnabled=canReacquire,Margin=new(0,2,0,8)},"Content",L.Get("EpUByS"));
        L.Set(split,"ToolTip",L.Get(canReacquire?"AiJVDw":"BCrv16"));fitting.Children.Add(split);
        var actions=new WrapPanel();
        var recalculate=Button(L.Get("ADDYph"),()=>
        {
            if(!TryBezierOptions(tolerance.Text,span.Text,out var error,out var window) || resolution.SelectedItem is not ComboBoxItem{Tag:int sam})return;
            _=RecalculateSelectedBezierRegion(region,sam,error,window,split.IsChecked==true);
        });recalculate.IsEnabled=region.RawMask!=null;recalculate.Margin=new(0,0,4,4);actions.Children.Add(recalculate);
        var makeGlobal=Button(L.Get("BCrv05"),()=>
        {
            if(!TryBezierOptions(tolerance.Text,span.Text,out var error,out var window) || resolution.SelectedItem is not ComboBoxItem{Tag:int sam})return;
            MakeBezierOptionsGlobal(sam,error,window,split.IsChecked==true);
        },L.Get("BCrv17"));makeGlobal.Margin=new(0,0,4,4);actions.Children.Add(makeGlobal);
        actions.Children.Add(HelpIcon(L.Get(region.RawMask!=null?"BCrv08":"EMc5h0")));fitting.Children.Add(actions);
        if(region.Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId!=null))
        {
            var detach=Button(L.Get("ColDet"),()=>DetachSharedEdges(region),L.Get("ColDeH"));fitting.Children.Add(detach);
            fitting.Children.Add(HelpIcon(L.Get("ColEdH")));
        }
        panel.Children.Add(L.With(new Expander{Content=fitting,Foreground=B("TextBrush"),Margin=new(0,6,0,0),IsExpanded=true},"Header",L.Get("BCrv01")));
    }

    private async Task RefitSelectedRegion(string id,double tolerance,int span)
    {
        if(busy || document==null || mode=="Output")return;
        var selected=document.SourceRegions.Concat(document.PartRegions).FirstOrDefault(region=>region.Id==id);
        await RefitSelectedRegion(id,selected?.SamResolution??document.SamResolution,tolerance,span,selected?.SplitIslands??document.SplitIslands);
    }

    private async Task RefitSelectedRegion(string id,int samResolution,double tolerance,int span,bool splitIslands)
    {
        if(busy || document==null || mode=="Output")return;
        double globalTolerance=document.CurveTolerance;int globalSpan=document.CurveMaxSpan,globalResolution=document.SamResolution;bool globalSplit=document.SplitIslands;
        var request=Json.Decode<Document>(Json.Encode(document));
        request.SamResolution=samResolution;request.CurveTolerance=tolerance;request.CurveMaxSpan=span;request.SplitIslands=splitIslands;
        await RunBusy(L.Get("ADDYph"),async token=>
        {
            var updated=await worker.Send<Document>("refit_regions",request,token:token,options:new{regionIds=new[]{id},regionOutline=Preferences.Current.RegionOutline});
            updated.SamResolution=globalResolution;updated.CurveTolerance=globalTolerance;updated.CurveMaxSpan=globalSpan;updated.SplitIslands=globalSplit;
            document=updated;
            graph.Bind(document);MarkEdited(true);UpdatePreview();RefreshInspector();imageCanvas.SelectRegion(id);
            L.Set(status,"Text",L.Concat(L.Get("ADDYph"),CollapseResultText()));
        });UpdateCanvasRegions();RefreshInspector();
    }

    private async Task RecalculateSelectedBezierRegion(BezierRegion region,int samResolution,double tolerance,int span,bool splitIslands)
    {
        bool reacquire=region.PartId==null && !region.CacheKey.StartsWith("manual:",StringComparison.Ordinal) &&
            (region.SamResolution!=samResolution || (region.SplitIslands??document!.SplitIslands)!=splitIslands);
        if(!reacquire){await RefitSelectedRegion(region.Id,samResolution,tolerance,span,splitIslands);return;}
        if(busy || document==null || mode=="Output" || document.Layers.FirstOrDefault(layer=>layer.Id==region.LayerId) is not {} source)return;
        string sourceFingerprint=source.Fingerprint,prompt=region.Prompt,id=region.Id,liveKey=CalculationKey(document,source.Id);string? islandKey=region.IslandKey;int islandIndex=region.IslandIndex;
        var request=Json.Decode<Document>(Json.Encode(document));
        request.SamResolution=samResolution;request.CurveTolerance=tolerance;request.CurveMaxSpan=span;request.SplitIslands=splitIslands;
        foreach(var layer in request.Layers)layer.Cut=layer.Id==source.Id;
        var promptIds=request.Connections.Where(connection=>connection.LayerId==source.Id).Select(connection=>connection.PromptListId).ToHashSet();
        foreach(var node in request.PromptLists.Where(node=>promptIds.Contains(node.Id)))node.Text=prompt;
        await RunBusy(L.Get("BCrv18"),async token=>
        {
            var created=await SendCalculation("create_regions",request,token,new{regionOutline=Preferences.Current.RegionOutline});
            if(document?.Layers.FirstOrDefault(layer=>layer.Id==source.Id)?.Fingerprint!=sourceFingerprint ||
               !document.SourceRegions.Any(candidate=>candidate.Id==id) || CalculationKey(document,source.Id)!=liveKey)return;
            MergeRegions(document.SourceRegions,created.SourceRegions,source.Id,prompt);
            var selected=document.SourceRegions.FirstOrDefault(candidate=>candidate.LayerId==source.Id && candidate.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase) && candidate.IslandKey==islandKey)
                ??document.SourceRegions.FirstOrDefault(candidate=>candidate.LayerId==source.Id && candidate.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase) && candidate.IslandIndex==islandIndex)
                ??document.SourceRegions.FirstOrDefault(candidate=>candidate.LayerId==source.Id && candidate.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase));
            MarkEdited(true);UpdatePreview();RefreshInspector();if(selected!=null)imageCanvas.SelectRegion(selected.Id);
            L.Set(status,"Text",L.Get("BCrv10"));
        },allowEditing:true);
        RefreshList();UpdateCanvasRegions();RefreshInspector();
    }

    private bool CanDeleteEditableRegion(BezierRegion region)=>!busy && mode!="Output" && document!=null && !region.IsAlpha && !region.Deleted;

    private void UpdateRegionDeleteButtons()
    {
        if(inspectorRegions==null)return;
        foreach(var item in inspectorRegions.Items.OfType<ListBoxItem>())
            if(item is {Tag:BezierRegion region,Content:Grid row})
                foreach(var button in row.Children.OfType<Button>())button.IsEnabled=CanDeleteEditableRegion(region);
    }

    private void DeleteEditableRegion(string id)
    {
        var region=document?.SourceRegions.Concat(document.PartRegions).FirstOrDefault(r=>r.Id==id);
        if(region==null || !CanDeleteEditableRegion(region))return;
        bool focused=inspectorRegions?.IsKeyboardFocusWithin==true;
        var listed=inspectorRegions?.Items.OfType<ListBoxItem>().Select(i=>(BezierRegion)i.Tag).ToList()??[];
        int index=listed.FindIndex(r=>r.Id==id);
        var next=imageCanvas.ActiveRegionId==id && index>=0?listed.ElementAtOrDefault(index+1)??listed.ElementAtOrDefault(index-1):null;
        region.Deleted=true;MarkEdited(true);UpdateCanvasRegions();RefreshInspector();
        if(next!=null && inspectorRegions!=null)
            inspectorRegions.SelectedItem=inspectorRegions.Items.OfType<ListBoxItem>().FirstOrDefault(i=>i.Tag is BezierRegion r && r.Id==next.Id);
        if(inspectorRegions!=null)
        {
            if(inspectorRegions.SelectedItem!=null)inspectorRegions.ScrollIntoView(inspectorRegions.SelectedItem);
            if(focused)inspectorRegions.Focus();
        }
    }
}
