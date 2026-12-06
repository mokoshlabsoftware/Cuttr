using System.Windows;
using System.Windows.Controls;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private enum RegionFreshness { NoPrompts, Missing, Stale, Current }
    private readonly CheckBox regionToggle=L.With(L.With(new global::System.Windows.Controls.CheckBox(){IsChecked=true,VerticalAlignment=VerticalAlignment.Center}, "Content", L.Get("EB1HMu")), "ToolTip", L.Get("CjFG9k"));
    private readonly CheckBox regionPoints=L.With(L.With(new global::System.Windows.Controls.CheckBox(){IsChecked=false,VerticalAlignment=VerticalAlignment.Center}, "Content", L.Get("BK482m")), "ToolTip", L.Get("BksvGK"));
    private Button? recalculateAllRegionsButton;
    private void BuildRegionTools(Panel tools)
    {
        recalculateAllRegionsButton=AsyncButton(L.Get("RAll01"),RecalculateAllRegions,L.Get("RAll02"));
        recalculateAllRegionsButton.Background=B("PanelBrush");
        tools.Children.Add(recalculateAllRegionsButton);
        regionToggle.Click+=(_,_)=>UpdateCanvasRegions();regionPoints.Click+=(_,_)=>UpdateCanvasRegions();
        imageCanvas.CutPreviewSource=async item=>
        {
            var layer=document?.Layers.Find(l=>l.LayerOutline==item.Region && l.VectorSource!=null);
            if(layer==null || layer.CastShadow!=null || beforeEffects)return null;
            if(layer.ReconstructionSource is {} reconstruction)
            {
                var registered=await worker.Send<LayerBacking>("reconstruction_source_preview",document,
                    options:reconstruction,reportProgress:false);
                return new ImageItem(worker.Asset(registered.Image),new(registered.Left,registered.Top,registered.Width,registered.Height));
            }
            var parent=document!.Layers.Find(l=>l.Id==layer.VectorParentId);
            var source=layer.VectorSource!;
            if(parent!=null && parent.FillOccluderId!=layer.Id)
                return new ImageItem(worker.Asset(parent.Image),new(parent.Left,parent.Top,parent.Width,parent.Height));
            return new ImageItem(worker.Asset(source.Image),new(source.Left,source.Top,source.Width,source.Height));
        };
        imageCanvas.WorkspaceOutlines=()=>document?.Layers.Where(l=>!l.IsInitialImage && l.LayerOutline!=null)
            .Select(l=>l.LayerOutline!) ?? [];
        imageCanvas.LinkedOutlineEdited+=id=>{if(!pendingCurveLayers.Contains(id))pendingCurveLayers.Add(id);};
        imageCanvas.SharedEdgeSplit+=(first,second)=>
        {
            if(document==null)return;
            foreach(var layer in document.Layers)
                if(layer.CommonEdgeWidths is {} widths && widths.TryGetValue(first,out var distance))
                    widths[second]=distance;
        };
        imageCanvas.DragGeometryChanged+=PreviewDraggedFiller;
        imageCanvas.RegionEdited+=async ()=>
        {
            var layer=document?.Layers.FirstOrDefault(layer=>
                (layer.LayerOutline!=null && layer.LayerOutline.Id==imageCanvas.ActiveRegionId) ||
                (layer.FillerOutline!=null && layer.FillerOutline.Id==imageCanvas.ActiveRegionId) || ReconstructionEffect(layer,imageCanvas.ActiveRegionId)!=null);
            if(layer==null && document!=null)SharedRegionGeometry.Synchronize(document.SourceRegions,imageCanvas.ActiveRegionId);
            if(curveRenderLayerId==null)curveBaseline=layer?.LayerOutline?.Id==imageCanvas.ActiveRegionId?snapshot:null;
            if(layer?.LayerOutline?.Id!=imageCanvas.ActiveRegionId)curveBaseline=null;
            imageCanvas.RefreshSharedGeometry();MarkEdited(layer==null);
            if(layer?.VectorSource!=null)await UpdateCurveCut(layer);
        };
        imageCanvas.ElementSelected+=()=>
        {
            RefreshInspectorEditTarget();
            RefreshAnchorInspector();
            RefreshRegionSelection();
            if(!EditingLayers && curveEditorTab!=null && imageCanvas.ActiveRegionId!=null)inspectorTabs.SelectedItem=curveEditorTab;
        };
        imageCanvas.RegionDeleteRequested+=DeleteEditableRegion;
        imageCanvas.RegionCreated+=region=>
        {
            if(document==null || !CanEditWorkspaceGeometry || document.Layers.FirstOrDefault(l=>l.Id==region.LayerId) is not {} source)return;
            if(region.IsLayerOutline)
            {
                if(region.IsReconstructionShape)
                {
                    if(ReconstructionEffect(source,region.Id) is not {} fx)return;
                    fx.Shape=region;
                }
                else if(region.IsFillerOutline)source.FillerOutline=region;
                else source.LayerOutline=region;
                MarkEdited(false);UpdateCanvasRegions();imageCanvas.SelectRegion(region.Id);
                if(source.VectorSource!=null)_=UpdateCurveCut(source);
                return;
            }
            var node=LayerPromptLists(source).SingleOrDefault();
            if(node==null)
            {
                if(!EditingLayers)return;
                node=AttachLayerPromptNode(source);
            }
            node.Text=string.Join('\n',node.Prompts.Append(region.Prompt));source.Cut=true;
            document.SourceRegions.Add(region);CommitLayerPrompts();imageCanvas.SelectRegion(region.Id);
        };
        imageCanvas.RegionSelected+=id=>
        {
            if (EditingLayers && document!.Layers.FirstOrDefault(l=>!l.IsInitialImage &&
                (l.LayerOutline?.Id==id || l.FillerOutline?.Id==id || ReconstructionEffect(l,id)!=null)) is {} owner && selectedLayerId!=owner.Id)
            {
                SelectLayerRow(owner);
                RefreshList(); UpdatePreview(); RefreshInspector();
            }
            RefreshInspectorEditTarget();
            var region=document?.SourceRegions.FirstOrDefault(r=>r.Id==id)??document?.Outputs.Select(r=>r.Region).FirstOrDefault(r=>r?.Id==id);
            if(region!=null)L.Set(status,"Text",L.Concat(region.DisplayName??region.Prompt, L.Get("ADSBvm")));
            if(!EditingLayers && curveEditorTab!=null)inspectorTabs.SelectedItem=curveEditorTab;
        };
    }
    private void UpdateRegionTools()
    {
        var editingVisible=!EditingLayers && document!=null && mode!="Output";
        regionToggle.Visibility=regionPoints.Visibility=editingVisible?Visibility.Visible:Visibility.Collapsed;
        if(recalculateAllRegionsButton!=null)
        {
            recalculateAllRegionsButton.Visibility=!EditingLayers && document!=null && mode!="Output"?Visibility.Visible:Visibility.Collapsed;
            recalculateAllRegionsButton.IsEnabled=!busy && RegionTargetLayers().Any();
        }
        bezierCurveSettingsButton.Visibility=document!=null && mode!="Output"?Visibility.Visible:Visibility.Collapsed;
        bezierCurveSettingsButton.IsEnabled=!busy;
        if(bezierCurveSettingsButton.Visibility!=Visibility.Visible)bezierCurveSettingsPopup.IsOpen=false;
        if(drawRegionButton!=null)drawRegionButton.IsEnabled=!busy && mode!="Output" && LayerPromptSource() is {HasPixels:true} source && (EditingLayers || LayerPromptLists(source).Count==1);
    }
    private IEnumerable<SourceLayer> RegionTargetLayers()
    {
        if(document==null)yield break;
        foreach(var layer in document.Layers.Where(layer=>layer.HasPixels && layer.Kind!="group"))
            if(LayerPromptLists(layer).Any(node=>node.Prompts.Length>0))yield return layer;
    }
    private bool RegionMatchesCurrentSettings(BezierRegion region,SourceLayer source)
    {
        if(region.CacheKey=="manual:"+source.Fingerprint)return true;
        var fitting=CollapseOptions.From(document!);
        // The switch schedules fitting during acquisition. A manual Fit regions
        // result remains current even when automatic fitting is turned off.
        if(!fitting.CollapseSharedSpaces && region.CollapseSettings?.CollapseSharedSpaces==true)fitting.CollapseSharedSpaces=true;
        return region.SourceFingerprint==source.Fingerprint && region.Threshold==document!.Threshold &&
            region.SamResolution==document.SamResolution && region.OutlineRadius==Preferences.Current.RegionOutline &&
            (region.CurveTolerance??1)==document.CurveTolerance &&
            (region.CurveMaxSpan??64)==document.CurveMaxSpan &&
            (region.SplitIslands??true)==document.SplitIslands &&
            region.CapHoles==document.CapHoles &&
            (region.ArtifactThreshold??0)==document.ArtifactThreshold &&
            (region.MinIslandAlpha??4)==document.MinIslandAlpha &&
            Json.Encode(region.CollapseSettings??new CollapseOptions())==Json.Encode(fitting) &&
            (region.CollapseSettings?.CollapseSharedSpaces!=true || region.CollapseVersion==CollapseOptions.AlgorithmVersion);
    }
    private RegionFreshness LayerRegionFreshness(SourceLayer source)
    {
        var prompts=LayerPromptLists(source).SelectMany(node=>node.Prompts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var regions=document!.SourceRegions.Where(region=>region.LayerId==source.Id && !region.IsAlpha).ToList();
        if(prompts.Count==0)return regions.Count==0?RegionFreshness.NoPrompts:RegionFreshness.Stale;
        if(regions.Count==0)return RegionFreshness.Missing;
        return prompts.All(prompt=>regions.Any(region=>region.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase) && RegionMatchesCurrentSettings(region,source))) &&
            regions.All(region=>prompts.Contains(region.Prompt) && RegionMatchesCurrentSettings(region,source))?RegionFreshness.Current:RegionFreshness.Stale;
    }
    private string RegionFreshnessText(RegionFreshness freshness)=>L.Get(freshness switch
    {
        RegionFreshness.Current=>"RStat1",RegionFreshness.Stale=>"RStat2",RegionFreshness.Missing=>"RStat3",_=>"RStat4"
    });
    private void UpdateCanvasRegions()
    {
        if(imageCanvas.HideLayerGuides || document==null || mode is "Output" or "Art" || !EditingLayers && regionToggle.IsChecked!=true)
        {imageCanvas.SetRegions([],false,false);return;}
        var items=new List<RegionItem>();
        var source = document.Layers.FirstOrDefault(layer=>layer.Id==selectedLayerId);
        if (EditingLayers)
        {
            foreach (var layer in WorkspaceLayersInOrder())
            {
                bool isolatedLayer=isolate.IsChecked==true && selectedFolderId==null && layer==source;
                if (layer.IsLatent && !isolatedLayer || isolate.IsChecked==true && selectedFolderId==null && !isolatedLayer) continue;
                bool reference = layer.IsInitialImage || layer != source;
                if (reference && !isolatedLayer && !LayerIsVisible(layer)) continue;
                var bounds = new Rect(layer.Left,layer.Top,layer.Width,layer.Height);
                string alpha = worker.Asset(layer.Image);
                if ((layer.ShowRegions || layer.ShowPoints) && layer.LayerOutline is {} outline)
                    items.Add(new(outline,bounds,alpha,reference,!layer.IsInitialImage,layer.ShowRegions,layer.ShowPoints));
                if ((layer.ShowRegions || layer.ShowPoints) && layer.FillerOutline is {} filler)
                    items.Add(new(filler,bounds,alpha,reference,!layer.IsInitialImage,layer.ShowRegions,layer.ShowPoints));
                foreach(var patch in layer.Reconstructions.Where(p=>p.ShowRegions || p.ShowPoints))
                    foreach(var fx in patch.Effects.Where(f=>f.Shape!=null && (f.Visible && patch.Visible || f.Shape.Id==editingPatchShape)))
                        items.Add(new(fx.Shape!,new(patch.Left,patch.Top,patch.Width,patch.Height),
                            worker.Asset(patch.Image),reference || fx.Shape!.Id!=editingPatchShape,true,patch.ShowRegions,patch.ShowPoints));
            }
        }
        if(source != null && (isolate.IsChecked==true && selectedFolderId==null || LayerIsVisible(source)))
        {
            var bounds=new Rect(source.Left,source.Top,source.Width,source.Height);
            string alpha=worker.Asset(source.Image);
            foreach(var region in document.SourceRegions.Where(r=>r.LayerId==source.Id && !r.Deleted))
                if(region.IsRejected || (!region.IsAlpha && !inspectParts) || (!EditingLayers && region.IsAlpha && source.ShowAlphaCutout))
                    items.Add(new(region,bounds,alpha));
            if(inspectParts)foreach(var region in LayerParts(source))
                items.Add(new(region,bounds,alpha));
        }
        items=items.OrderBy(item=>item.Region.IsRejected).ToList();
        bool editingDuringRender = curveRenderLayerId != null;
        imageCanvas.SetRegions(items,!busy || editingDuringRender,EditingLayers || regionPoints.IsChecked==true);
    }
    private async Task CreateLayerRegions(string? onlyPrompt=null)
    {
        if(busy || document==null || LayerPromptSource() is not {} source)return;
        if(!LayerPromptLists(source).Any(node=>node.Prompts.Length>0))return;
        var request=Json.Decode<Document>(Json.Encode(document));
        var key=CalculationKey(document,source.Id);
        foreach(var layer in request.Layers)layer.Cut=layer.Id==source.Id;
        if(onlyPrompt!=null)
        {
            var ids=request.Connections.Where(c=>c.LayerId==source.Id).Select(c=>c.PromptListId).ToHashSet();
            foreach(var node in request.PromptLists.Where(n=>ids.Contains(n.Id)))node.Text=onlyPrompt;
        }
        await RunBusy(L.Get("CbmMuy"),async token=>
        {
            var created=await SendCalculation(onlyPrompt==null?"create_editable_regions":"create_regions",request,token,new{regionOutline=Preferences.Current.RegionOutline});
            if(key!=CalculationKey(document!,source.Id))return;
            MergeRegions(document!.SourceRegions,created.SourceRegions,source.Id,onlyPrompt);
            if(onlyPrompt==null)MergeRegions(document.PartRegions,created.PartRegions,source.Id);
            var regions=document.SourceRegions;
            if(selectedLayerId==source.Id){inspectParts=false;regionToggle.IsChecked=true;regionPoints.IsChecked=true;}
            MarkEdited(true);UpdatePreview();
            if(selectedLayerId==source.Id && onlyPrompt!=null && regions.FirstOrDefault(r=>r.LayerId==source.Id && r.Prompt.Equals(onlyPrompt,StringComparison.OrdinalIgnoreCase)) is {} selected)imageCanvas.SelectRegion(selected.Id);
            L.Set(status,"Text",L.Concat(L.Format("Bc51nd", regions.Count(r=>r.LayerId==source.Id && !r.IsAlpha), source.Name),CollapseResultText(source.Id)));
        },allowEditing:true);
        RefreshList();UpdateCanvasRegions();
        if(selectedLayerId==source.Id && System.Windows.Input.Keyboard.FocusedElement is not TextBox)RefreshInspector();
    }
    private async Task RecalculateAllRegions()
    {
        if(busy || document==null)return;
        var targets=RegionTargetLayers().ToArray();
        if(targets.Length==0){L.Set(status,"Text",L.Get("RAll05"));return;}
        var targetIds=targets.Select(layer=>layer.Id).ToHashSet();
        var keys=targets.ToDictionary(layer=>layer.Id,layer=>CalculationKey(document,layer.Id));
        var request=Json.Decode<Document>(Json.Encode(document));
        foreach(var layer in request.Layers)layer.Cut=targetIds.Contains(layer.Id);
        int applied=0,skipped=0;
        await RunBusy(L.Get("RAll03"),async token=>
        {
            var created=await SendCalculation("create_editable_regions",request,token,new{regionOutline=Preferences.Current.RegionOutline});
            foreach(var id in targetIds)
            {
                if(document!.Layers.All(layer=>layer.Id!=id) || keys[id]!=CalculationKey(document,id)){skipped++;continue;}
                MergeRegions(document.SourceRegions,created.SourceRegions,id);
                MergeRegions(document.PartRegions,created.PartRegions,id);
                // Show the calculated selection outlines, even if the inspector
                // previously displayed unexpanded ownership parts.
                if(selectedLayerId==id)inspectParts=false;
                applied++;
            }
            if(applied>0)
            {
                regionToggle.IsChecked=true;regionPoints.IsChecked=true;MarkEdited(true);UpdatePreview();
            }
            L.Set(status,"Text",L.Concat(L.Format("RAll04",applied,skipped),CollapseResultText()));
        },allowEditing:true);
        RefreshList();UpdateCanvasRegions();RefreshInspector();
    }

    private void BeginManualRegion()
    {
        if(busy || document==null || mode=="Output" || LayerPromptSource() is not {HasPixels:true} source || (!EditingLayers && LayerPromptLists(source).Count!=1))return;
        inspectParts=false;
        int number=1;var prompts=LayerPromptLists(source).SelectMany(p=>p.Prompts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while(prompts.Contains("Region "+number))number++;
        var region=new BezierRegion{LayerId=source.Id,Prompt="Region "+number,CacheKey="manual:"+source.Fingerprint,
            SourceFingerprint=source.Fingerprint,Threshold=document.Threshold,SamResolution=document.SamResolution,
            OutlineRadius=Preferences.Current.RegionOutline,CurveTolerance=document.CurveTolerance,CurveMaxSpan=document.CurveMaxSpan,
            SplitIslands=document.SplitIslands,CapHoles=document.CapHoles,ArtifactThreshold=document.ArtifactThreshold,MinIslandAlpha=document.MinIslandAlpha,Contours=[new()]};
        regionToggle.IsChecked=true;regionPoints.IsChecked=true;UpdateCanvasRegions();
        imageCanvas.BeginRegion(new(region,new(source.Left,source.Top,source.Width,source.Height),worker.Asset(source.Image)));
        inspectorTabs.SelectedItem=curveEditorTab;L.Set(status,"Text",L.Get("AwIi80"));
    }
}
