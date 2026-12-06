using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly HashSet<string> openFxSections=[];
    private WorkerClient? fxRenderer, previewRenderer;
    private readonly HashSet<string> pendingFxOwners=[];
    private string? inspectedEffect, inspectedPatch, previewKey;
    private Document? previewDocument;
    private Task<bool>? preparedPreview;
    private Task latestPixels=Task.CompletedTask;
    private CancellationTokenSource? pixelCancellation,previewCancellation,prepareCancellation;
    private long fxRevision;
    private Exception? liveFailure;
    private bool shuttingDown;
    private WorkerClient? fillerDragWorker;
    private CancellationTokenSource? fillerDragCancel;
    private void PreviewDraggedFiller(BezierRegion? shape)
    {
        if(fillerDragCancel is {} previous)
        {
            _=previous.CancelAsync();
            fillerDragCancel=null;
            imageCanvas.SetDraftPixels(null,null);
        }
        if(shape==null || document is not {} live || beforeEffects || shuttingDown)return;
        var owner=live.Layers.Find(l=>l.Id==shape.LayerId);
        if(owner==null || shape!=owner.LayerOutline && shape!=owner.FillerOutline)return;
        var target=FillerTarget(owner);
        if(target==null)return;
        if(activeCurveRender is { IsCancellationRequested:false } running)
        {
            ++curveRenderRevision;
            _=running.CancelAsync();
        }
        var cancel=fillerDragCancel=new();
        _=RenderDraggedFiller(live,owner.Id,shape.Id,target,cancel);
    }

    private async Task RenderDraggedFiller(Document live,string ownerId,string shapeId,SourceLayer target,CancellationTokenSource cancel)
    {
        try
        {
            await Task.Delay(120,cancel.Token);
            var state=CaptureSnapshot();
            var request=await Task.Run(()=>HistoryCodec.Restore(state),cancel.Token);
            var owner=request.Layers.Single(l=>l.Id==ownerId);
            var shape=owner.FillerOutline?.Id==shapeId?owner.FillerOutline:owner.LayerOutline;
            if(shape==null)return;
            shape.Edited=true;shape.TransferredSpans.Clear();
            var workerClient=fillerDragWorker??=new(worker.DirectoryPath);
            var frames=new FillerFrames(this,target,imageCanvas.FillEditPoint,
                ()=>!cancel.IsCancellationRequested && document==live && imageCanvas.IsEditingRegion);
            var path=await workerClient.Send<string>("preview_filler_drag",request,
                options:new{layerId=ownerId,targetId=target.Id,fillerPreview=frames.Options},token:cancel.Token,reportProgress:false,fillerFrame:frames.Receive);
            if(frames.Shown)return;
            var bitmap=await Controls.ImageAssetCache.GetAsync(worker.Asset(path),Math.Min(1536,target.Width));
            if(!cancel.IsCancellationRequested && document==live && imageCanvas.IsEditingRegion)
                imageCanvas.SetDraftPixels(target.Id,bitmap);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!cancel.IsCancellationRequested)AppLog.Write("Fill shape preview",ex.Message);}
        finally{if(fillerDragCancel!=cancel)cancel.Dispose();}
    }
    private static void Supersede(ref CancellationTokenSource? previous)
    {
        if(previous is {} old){previous=null;_=old.CancelAsync();}
    }
    private sealed record ComparisonImages(Dictionary<string,string> Layers,Dictionary<string,LayerBacking?> Folders);
    private ComparisonImages? beforeImages;
    private Document? comparisonDocument;
    private WorkerClient? comparisonWorker;
    private CancellationTokenSource? comparisonCancellation;
    private bool beforeEffects;
    private void ClearComparison()
    {
        Supersede(ref comparisonCancellation);
        beforeEffects=false;beforeImages=null;comparisonDocument=null;
    }
    private async Task SetComparison(bool before,SourceLayer layer,ReconstructionAttachment patch,LayerEffect fx)
    {
        Supersede(ref comparisonCancellation);
        beforeEffects=before;
        imageCanvas.SetDraftPixels(null,null);
        ConfigureLattice(layer,patch,fx);UpdatePreview();
        if(!before){L.Set(status,"Text","Showing reconstruction effects");return;}
        if(beforeImages!=null){L.Set(status,"Text",L.Get("FsPrev"));return;}
        comparisonDocument=document;
        var cancel=comparisonCancellation=new();
        try
        {
            L.Set(status,"Text","Rendering before view…");
            var state=CaptureSnapshot();
            var copy=await Task.Run(()=>HistoryCodec.Restore(state),cancel.Token);
            var service=comparisonWorker??=new(worker.DirectoryPath);
            var result=await service.Send<ComparisonImages>("compare_reconstruction",copy,
                options:new{layerId=layer.Id,patchId=patch.Id,effectId=fx.Id},token:cancel.Token,reportProgress:false);
            if(cancel.IsCancellationRequested || !beforeEffects || document!=comparisonDocument)return;
            beforeImages=result;UpdatePreview();L.Set(status,"Text",L.Get("FsPrev"));
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            if(cancel.IsCancellationRequested)return;
            ClearComparison();RefreshInspector();UpdatePreview();L.Set(status,"Text",ex.Message);
        }
    }
    private void LeaveEffectInspector()
    {
        ClearComparison();openFxSections.Clear();
        inspectedPatch=inspectedEffect=previewKey=null;preparedPreview=null;previewDocument=null;
        Supersede(ref prepareCancellation);Supersede(ref previewCancellation);
        imageCanvas.SetDraftPixels(null,null);imageCanvas.SetLattice(null,null,null);
    }
    private void InspectReconstruction(ReconstructionAttachment patch,LayerEffect fx)
    {
        if(document?.Layers.Find(l=>l.Reconstructions.Contains(patch)) is not {} layer)return;
        if(selectedLayerId!=layer.Id || inspectedPatch!=patch.Id || inspectedEffect!=fx.Id)SelectLayerRow(layer);
        inspectedPatch=patch.Id;inspectedEffect=fx.Id;
        if(layer.IsLatent)isolate.IsChecked=true;
        inspectorTabs.SelectedItem=paintToggle.IsChecked==true?paintTab:inspectorTab;
        RefreshInspector();RefreshList();UpdatePreview();
    }
    private bool ShowReconstructionInspector()
    {
        var layer=document?.Layers.Find(l=>l.Id==selectedLayerId);
        var patch=layer?.Reconstructions.Find(p=>p.Id==inspectedPatch);
        var fx=patch?.Effects.Find(e=>e.Id==inspectedEffect);
        if(layer==null || patch==null || fx==null)return false;
        if(comparisonDocument!=null && comparisonDocument!=document)ClearComparison();
        inspector.Children.Add(Text(EffectTitle(fx.Kind),16));
        var compare=new CheckBox{Content="Show effects",IsChecked=!beforeEffects,Margin=new(0,6,0,6)};
        compare.Click+=async (_,_)=>await SetComparison(compare.IsChecked!=true,layer,patch,fx);
        inspector.Children.Add(compare);
        var controls=new WrapPanel();
        controls.Children.Add(OverlayButton("regions","Show reconstruction boundary",patch.ShowRegions,()=>TogglePatchOverlay(layer,patch,fx,"regions")));
        controls.Children.Add(OverlayButton("points","Show reconstruction anchors",patch.ShowPoints,()=>TogglePatchOverlay(layer,patch,fx,"points")));
        controls.Children.Add(OverlayButton("lattice","Show lattice handles",patch.ShowLattice,()=>TogglePatchOverlay(layer,patch,fx,"lattice")));
        controls.Children.Add(LayerIcon("O","Edit reconstruction mask",()=>EditPatchShape(layer,patch,fx)));
        inspector.Children.Add(controls);
        inspector.Children.Add(Button(L.Get("RxExtr"),()=>_=ChooseReconstructionExtraction(layer,patch,fx)));
        if (fx.Shape is {} shape) AddSelectionModes(inspector,layer,shape);
        var latticeControls=new StackPanel();
        void Count(string label,string key)
        {
            var row=new DockPanel{Margin=new(0,2,0,2)};
            var caption=Text(label,12);caption.Width=100;row.Children.Add(caption);
            var count=new ComboBox{ItemsSource=Controls.ReconstructionLattice.Counts,SelectedItem=fx.Get(key,3)};
            Identify(count,label);row.Children.Add(count);latticeControls.Children.Add(row);
            count.SelectionChanged+=(_,_)=>{
                if(count.SelectedItem is not int n || document?.Layers.Contains(layer)!=true)return;
                fx.Set(key,n);patch.ShowLattice=true;RecordReconstructionSettings(layer,patch,fx);MarkEdited(false);
                InspectReconstruction(patch,fx);
            };
        }
        Count("Columns","latticeColumns");Count("Rows","latticeRows");
        latticeControls.Children.Add(Button("Reset lattice",()=>{
            Controls.ReconstructionLattice.Reset(fx);ConfigureLattice(layer,patch,fx);ScheduleReconstruction(layer,patch,fx);
        }));
        var draft=new LayerEffect{Kind=fx.Kind,Settings=new(fx.Settings)};
        var panel=new LayerEffectPanel(draft,null,()=>
        {
            if(busy || document?.Layers.Contains(layer)!=true)return;
            foreach(var setting in draft.Settings.Where(kv=>kv.Key is not ("offsets" or "latticeField" or "latticeColumns" or "latticeRows")))fx.Settings[setting.Key]=setting.Value;
            ScheduleReconstruction(layer,patch,fx);
        },openFxSections,latticeControls){IsEnabled=!busy};
        inspector.Children.Add(panel);
        if(PaintActive)return true;
        ConfigureLattice(layer,patch,fx);
        string key=patch.Id+":"+fx.Id+":"+fx.Shape?.HistoryRevision;
        if(previewKey!=key || previewDocument!=document)
        {
            Supersede(ref prepareCancellation);
            var cancel=prepareCancellation=new();
            previewKey=key;previewDocument=document;
            preparedPreview=PreparePreview(snapshot,layer.Id,patch.Id,fx.Id,key,cancel.Token);
        }
        if (fx.Shape is {} debugShape) AddAnchorInspector(debugShape);
        return true;
    }

    private async Task ChooseReconstructionExtraction(SourceLayer owner, ReconstructionAttachment patch, LayerEffect effect)
    {
        if (busy || document is not {} current) return;
        var picker = new OpenFileDialog { Title=L.Get("DvMask"), Filter=L.Get("BlyMfl") };
        if (picker.ShowDialog(Shell)!=true) return;
        var dialog = new Window { Owner=Shell, Width=360, SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize, WindowStartupLocation=WindowStartupLocation.CenterOwner };
        LicenseWindowParts.ApplyTheme(dialog);
        L.Set(dialog,"Title",L.Get("RxExtr"));
        var panel=new StackPanel { Margin=new(16) };
        dialog.Content=panel;
        panel.Children.Add(Text(L.Get("BlyNam"),12));
        var name=new TextBox { Text=Path.GetFileNameWithoutExtension(picker.FileName), Margin=new(0,4,0,8) };
        Identify(name,L.Get("BlyNam"));
        panel.Children.Add(name);
        var masked=new CheckBox { Content=L.Get("RxMask"), Margin=new(0,4,0,8) };
        panel.Children.Add(masked);
        var extract=Button(L.Get("RxExtr"),()=>dialog.DialogResult=true);
        extract.IsDefault=true;
        name.TextChanged+=(_,_)=>extract.IsEnabled=!string.IsNullOrWhiteSpace(name.Text);
        panel.Children.Add(extract);
        dialog.Loaded+=(_,_)=>{name.Focus();name.SelectAll();};
        if (dialog.ShowDialog()!=true) return;
        var source=new ReconstructionSource(owner.Id,patch.Id,effect.Id,masked.IsChecked==true);
        await RunBusy(L.Get("RxExtr"),async token=>
        {
            var updated=await worker.Send<Document>("extract_from_reconstruction",current,path:picker.FileName,
                token:token,options:new { source, name=name.Text.Trim() });
            token.ThrowIfCancellationRequested();
            var ids=current.Layers.Select(l=>l.Id).ToHashSet();
            var piece=updated.Layers.Single(l=>!ids.Contains(l.Id));
            document=updated;
            SelectLayerRow(piece);
            foreach(var folder in FolderLineage(piece.FolderId))collapsedGroups.Remove(folder.Id);
            if(!piece.Name.Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase))filter.Clear();
            graph.Bind(updated);MarkEdited(false);SetMode("Source");
        });
        RefreshInspector();
    }
    private async Task<bool> PreparePreview(HistorySnapshot state,string layerId,string patchId,string effectId,string key,CancellationToken token)
    {
        try
        {
            var service=previewRenderer??=new(worker.DirectoryPath);
            var copy=await Task.Run(()=>HistoryCodec.Restore(state),token);
            return await service.Send<bool>("prepare_reconstruction_preview",copy,options:new{layerId,patchId,effectId,key},token:token,reportProgress:false);
        }
        catch(OperationCanceledException){return false;}
        catch(Exception ex){AppLog.Write("Reconstruction preview",ex.Message);return false;}
    }
    private void ConfigureLattice(SourceLayer layer,ReconstructionAttachment patch,LayerEffect fx)
    {
        if(imageCanvas.HideLayerGuides || beforeEffects || !patch.ShowLattice || mode!="Source" || !patch.Visible || !fx.Visible ||
           (!LayerIsVisible(layer) && !(isolate.IsChecked==true && selectedLayerId==layer.Id)))
        {imageCanvas.SetLattice(null,null,null);return;}
        imageCanvas.SetLattice(new Rect(patch.Left,patch.Top,patch.Width,patch.Height),new Controls.ReconstructionLattice(fx),
            ()=>ScheduleReconstruction(layer,patch,fx));
    }
    private void EditPatchShape(SourceLayer layer,ReconstructionAttachment patch,LayerEffect fx)
    {
        if(fx.Shape==null)return;
        patch.ShowPoints=patch.ShowRegions=true;EditWorkspaceShape(layer,fx.Shape);
        InspectReconstruction(patch,fx);
    }
    private void TogglePatchOverlay(SourceLayer layer,ReconstructionAttachment patch,LayerEffect fx,string which)
    {
        if(which=="points")patch.ShowPoints=!patch.ShowPoints;
        else if(which=="regions")patch.ShowRegions=!patch.ShowRegions;
        else patch.ShowLattice=!patch.ShowLattice;
        MarkEdited(false);InspectReconstruction(patch,fx);
    }
    private void ScheduleReconstruction(SourceLayer owner,ReconstructionAttachment patch,LayerEffect fx)
    {
        if(shuttingDown)return;
        RecordReconstructionSettings(owner,patch,fx);
        MarkEdited(false,"fx:"+fx.Id);pendingFxOwners.Add(owner.Id);
        long revision=++fxRevision;
        Supersede(ref pixelCancellation);Supersede(ref previewCancellation);
        var final=pixelCancellation=new();var quick=previewCancellation=new();
        liveFailure=null;
        if(!beforeEffects && preparedPreview!=null && previewKey!=null)
            _=QuickPreview(preparedPreview,previewKey,new(fx.Settings),owner.Id,patch.Visible,fx.Visible,revision,quick.Token);
        latestPixels=FinalPixels(document!,snapshot,pendingFxOwners.ToArray(),revision,final.Token);
    }
    private async Task QuickPreview(Task<bool> ready,string key,Dictionary<string,System.Text.Json.JsonElement> settings,
        string owner,bool patchVisible,bool effectVisible,long revision,CancellationToken token)
    {
        try
        {
            if(!await ready.WaitAsync(token))return;
            await Task.Delay(14,token);
            var png=await previewRenderer!.Send<string>("reconstruction_preview",options:new{key,settings,patchVisible,effectVisible},token:token,reportProgress:false);
            var bitmap=await Task.Run(()=>
            {
                using var stream=new MemoryStream(Convert.FromBase64String(png));
                var frame=new BitmapImage();
                frame.BeginInit();frame.CacheOption=BitmapCacheOption.OnLoad;frame.StreamSource=stream;frame.EndInit();
                frame.Freeze();return frame;
            },token);
            if(!beforeEffects && !token.IsCancellationRequested && revision==fxRevision && pendingFxOwners.Count>0 && previewKey==key && mode=="Source")
                imageCanvas.SetDraftPixels(owner,bitmap);
        }
        catch(OperationCanceledException){}
        catch(Exception e){AppLog.Write("Reconstruction preview",e.Message);}
    }
    private async Task FinalPixels(Document live,HistorySnapshot state,string[] owners,long revision,CancellationToken token,SourceLayer? filler=null)
    {
        var frames=filler==null?null:new FillerFrames(this,filler,null,()=>!token.IsCancellationRequested && revision==fxRevision && document==live);
        try
        {
            await Task.Delay(180,token);
            var request=await Task.Run(()=>HistoryCodec.Restore(state),token);
            var service=fxRenderer??=new(worker.DirectoryPath);
            var updated=await service.Send<Document>("render_reconstructions",request,options:new{layerIds=owners,fillerPreview=frames?.Options},
                token:token,reportProgress:false,fillerFrame:frames==null?null:frames.Receive);
            if(token.IsCancellationRequested || revision!=fxRevision || document!=live)return;
            foreach(var layer in live.Layers)
            {
                var result=updated.Layers.Find(l=>l.Id==layer.Id);
                if(result==null || layer.Image==result.Image)continue;
                layer.Image=result.Image;layer.Thumbnail=result.Thumbnail;layer.Fingerprint=result.Fingerprint;layer.HasPixels=result.HasPixels;
                if(layer.LayerOutline!=null)layer.LayerOutline.CacheKey=result.Fingerprint;
            }
            pendingFxOwners.Clear();UpdatePreview();RefreshList();snapshot=CaptureSnapshot();
            await imageCanvas.WaitForImagesAsync();
            if(revision==fxRevision)imageCanvas.SetDraftPixels(null,null);
        }
        catch(OperationCanceledException){}
        catch(Exception e){if(revision==fxRevision){liveFailure=e;L.Set(status,"Text",e.Message);}}
        finally{frames?.Clear();}
    }
    private async Task FlushReconstruction()
    {
        Task current;
        do{current=latestPixels;await current;}while(current!=latestPixels);
        if(liveFailure!=null)throw new IOException("Unable to render reconstruction",liveFailure);
    }
    private void EndLiveRendering()
    {
        PreviewDraggedFiller(null);
        if(shuttingDown)fillerDragWorker?.Dispose();
        ++fxRevision;Supersede(ref pixelCancellation);LeaveEffectInspector();pendingFxOwners.Clear();liveFailure=null;
    }
}
