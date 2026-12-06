using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cuttr.App.Controls;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private string? curveRenderLayerId;
    private long curveRenderRevision;
    private readonly List<string> pendingCurveLayers = [];
    private bool CanEditWorkspaceGeometry => !busy || curveRenderLayerId != null;

    // Curve workers can rebase outlines and dependent cuts into new pixel frames.
    // Publish those fields together while keeping the live layers and their UI state.
    private void ApplyWorkspaceCurves(Document result)
    {
        var live=document!;
        var activeId=imageCanvas.ActiveRegionId;
        bool pickingEdges=imageCanvas.EditDomain==RegionEditDomain.Curves;
        var selectedIds=(pickingEdges?imageCanvas.SelectedCurves:imageCanvas.SelectedVertices).Select(v=>v.Id).ToHashSet();
        var primaryId=(pickingEdges?imageCanvas.SelectedCurve:imageCanvas.SelectedVertex)?.Id;
        var contourIds=imageCanvas.SelectedContourIds();
        var page=layerPages.SelectedItem as TabItem;
        var layers=live.Layers.ToDictionary(layer=>layer.Id);
        foreach(var rendered in result.Layers)
        {
            var layer=layers[rendered.Id];
            (layer.Image,layer.Thumbnail,layer.HasPixels,layer.Fingerprint)=
                (rendered.Image,rendered.Thumbnail,rendered.HasPixels,rendered.Fingerprint);
            (layer.Left,layer.Top,layer.Width,layer.Height)=(rendered.Left,rendered.Top,rendered.Width,rendered.Height);
            layer.LayerOutline=rendered.LayerOutline;
            layer.FillerOutline=rendered.FillerOutline;
            layer.VectorOwnership=rendered.VectorOwnership;
            layer.VectorOwnershipReference=rendered.VectorOwnershipReference;
            layer.VectorExclusion=rendered.VectorExclusion;
            layer.BrowCutout=rendered.BrowCutout;
            layer.MergeInputs=rendered.MergeInputs;
            layer.CommonAreas=rendered.CommonAreas;
            layer.CommonEdgeWidths=rendered.CommonEdgeWidths;
            layer.CurveSensitivity=rendered.CurveSensitivity;
            foreach(var patch in rendered.Reconstructions)
            {
                var attachment=layer.Reconstructions.Single(p=>p.Id==patch.Id);
                foreach(var effect in patch.Effects.Where(e=>e.Shape!=null))
                    attachment.Effects.Single(e=>e.Id==effect.Id).Shape=effect.Shape;
            }
        }
        live.SourceRegions=result.SourceRegions;
        live.PartRegions=result.PartRegions;
        UpdatePreview();
        if(imageCanvas.DisplayedRegions.FirstOrDefault(item=>!item.ReferenceOnly && item.Region.Id==activeId) is {} selected)
        {
            imageCanvas.SelectRegion(selected.Region.Id);
            imageCanvas.RestoreContourSelection(contourIds);
            if(selectedIds.Count>0 && imageCanvas.EditDomain is RegionEditDomain.Vertices or RegionEditDomain.Curves)
                imageCanvas.SelectElements(selected.Region.Contours.SelectMany(c=>c.Vertices)
                    .Where(v=>selectedIds.Contains(v.Id)).OrderBy(v=>v.Id==primaryId));
        }
        RefreshInspector();
        if(page?.IsEnabled==true)layerPages.SelectedItem=page;
    }

    private bool EditingLayers => document?.LayerWorkspace == true;
    private bool ShowLegacyLayerControls => legacyLayerTest || document is { LayerWorkspace: false };

    private IEnumerable<SourceLayer> WorkspaceLayersInOrder()
    {
        var current = document!;
        return new LayerStack(current).Tree.SelectMany(node => node.Layers())
            .Concat(current.Layers.Where(layer => layer.IsLatent && layer.Id == selectedLayerId));
    }

    private bool CanDivide(SourceLayer? layer) =>
        EditingLayers && mode=="Source" && !busy && layer is { HasPixels: true, Kind: not "group" } && document!.Layers.Contains(layer);

    private async Task ChooseDivision(SourceLayer? source)
    {
        if (source == null || !CanDivide(source)) return;
        var dialog = new Window { Owner=Shell, Width=390, SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize, WindowStartupLocation=WindowStartupLocation.CenterOwner };
        LicenseWindowParts.ApplyTheme(dialog);
        L.Set(dialog, "Title", L.Get("DvCmd1"));
        var panel = new StackPanel { Margin=new(18) };
        dialog.Content=panel;
        var regions = LayerRegions(source).Where(r=>!r.Deleted && !r.IsAlpha && r.Contours.Count>0).ToList();
        var picker = new ComboBox { Margin=new(0,4,0,10) };
        picker.Items.Add(L.Get("DvPng1"));
        foreach(var region in regions) picker.Items.Add(region.DisplayName ?? region.Prompt);
        picker.SelectedIndex=regions.Count==1 ? 1 : 0;
        panel.Children.Add(Text(L.Get("DvMask"),12)); panel.Children.Add(picker);
        TextBox NameField(string key)
        {
            panel.Children.Add(Text(L.Get(key),12));
            var field=new TextBox { Margin=new(0,4,0,10) };
            Identify(field,L.Get(key)); panel.Children.Add(field); return field;
        }
        var first=NameField("DvFrst");
        var remainder=NameField("DvRest");
        if(picker.SelectedIndex>0) first.Text=regions[picker.SelectedIndex-1].Prompt;
        picker.SelectionChanged+=(_,_)=>{ if(picker.SelectedIndex>0)first.Text=regions[picker.SelectedIndex-1].Prompt; };
        var divide=Button(L.Get("DvCmd1"),()=>dialog.DialogResult=true);
        void ValidateNames() => divide.IsEnabled=first.Text.Trim().Length>0 && remainder.Text.Trim().Length>0 &&
            !first.Text.Trim().Equals(remainder.Text.Trim(),StringComparison.OrdinalIgnoreCase);
        first.TextChanged+=(_,_)=>ValidateNames(); remainder.TextChanged+=(_,_)=>ValidateNames();
        var placement = new ComboBox { Margin=new(0,4,0,10) };
        placement.Items.Add(L.Get("StOver"));
        placement.Items.Add(L.Get("StUndr"));
        placement.SelectedIndex=0;
        Identify(placement,L.Get("StPosn"));
        panel.Children.Add(Text(L.Get("StPosn"),12));panel.Children.Add(placement);
        divide.IsDefault=true; ValidateNames(); panel.Children.Add(divide);
        dialog.Loaded+=(_,_)=>first.Focus();
        if(dialog.ShowDialog()!=true)return;
        string? path=null;
        if(picker.SelectedIndex==0)
        {
            var file=new OpenFileDialog { Title=L.Get("DvMask"), Filter=L.Get("BlyMfl") };
            if(file.ShowDialog(Shell)!=true)return;
            path=file.FileName;
        }
        await DivideLayer(source,first.Text.Trim(),remainder.Text.Trim(),path,
            picker.SelectedIndex>0 ? regions[picker.SelectedIndex-1].Id : null,placement.SelectedIndex==0);
    }

    private sealed record DivisionResult(Document Document, int RemainderIslandCount);

    private sealed record EyeDivisionResult(Document Document, Dictionary<string,Dictionary<string,string>> Parts,
        List<string> Remainder, int RemainderIslandCount);

    private async Task ChooseEyeDivision(SourceLayer? source)
    {
        if (source == null || source.IsLatent || !CanDivide(source)) return;
        var picker = new OpenFileDialog { Title = L.Get("AyeMap"), Filter = L.Get("BlyMfl") };
        if (projectPath != null)
        {
            picker.InitialDirectory = Path.GetDirectoryName(projectPath);
            var adjacent = Path.ChangeExtension(projectPath, ".eyes.png");
            if (File.Exists(adjacent)) picker.FileName = adjacent;
        }
        if (picker.ShowDialog(Shell) != true) return;
        var current = document!;
        await RunBusy(L.Get("AyeDiv"), async token =>
        {
            var result = await worker.Send<EyeDivisionResult>("divide_eyes", current, path: picker.FileName,
                token: token, options: new { layerId = source.Id });
            token.ThrowIfCancellationRequested();
            document = result.Document;
            var selection = document.Layers.Single(l => l.Id == result.Parts["EYE_L"]["sclera"]);
            if (!selection.Name.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) filter.Clear();
            foreach (var folder in FolderLineage(selection.FolderId)) collapsedGroups.Remove(folder.Id);
            SelectLayerRow(selection);
            graph.Bind(document);
            MarkEdited(false);
            SetMode("Source");
            L.Set(status, "Text", L.Format("BlyEnd", source.Name, result.Parts.Values.Sum(parts => parts.Count) + result.Remainder.Count));
        });
        RefreshInspector();
    }

    private async Task DivideLayer(SourceLayer layer,string firstName,string remainderName,string? maskPath=null,string? regionId=null,
        bool firstOnTop=false)
    {
        if (!CanDivide(layer)) return;
        var current=document!;
        var oldIds=current.Layers.Select(candidate=>candidate.Id).ToHashSet();
        await RunBusy(L.Get("DvCmd1"),async token =>
        {
            var result=await worker.Send<DivisionResult>("divide_layer",current,path:maskPath,token:token,
                options:new { layerId=layer.Id, firstName, remainderName, regionId, firstOnTop, reportIslands=true,
                    alphaMagnetPx=maskPath==null?0:CommonSettings.Current.AlphaMagnetPx,
                    CommonSettings.Current.OutlineExpansionPx,CommonSettings.Current.FillDefaults,
                    islandAreaPercent=Preferences.Current.IslandAreaPercent, minLoopArea=Preferences.Current.MinimumLoopArea });
            var updated=result.Document;
            token.ThrowIfCancellationRequested();
            document=updated;
            var pieces=updated.Layers.Where(candidate=>!oldIds.Contains(candidate.Id)).ToList();
            var selection=pieces.First();
            SelectLayerRow(selection);
            if(!selection.Name.Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase))filter.Clear();
            foreach(var folder in FolderLineage(selection.FolderId))collapsedGroups.Remove(folder.Id);
            graph.Bind(updated); MarkEdited(false); SetMode("Source");
            L.Set(status,"Text",L.Format("BlyEnd",layer.Name,pieces.Count));
        });
        RefreshInspector();
    }

    private void AddCurveSensitivityControls(Panel panel, SourceLayer layer)
    {
        var heading = new DockPanel { Margin = new(0,12,0,4) };
        var value = Text(layer.CurveSensitivity.ToString(),13);
        DockPanel.SetDock(value,Dock.Right);
        heading.Children.Add(value);
        var help = HelpIcon(L.Get("CsHelp"));
        DockPanel.SetDock(help,Dock.Right);
        heading.Children.Add(help);
        heading.Children.Add(Text(L.Get("CsSens"),13));
        panel.Children.Add(heading);
        var slider = new Slider { Minimum=0, Maximum=100, Value=layer.CurveSensitivity, TickFrequency=1, IsSnapToTickEnabled=true };
        L.Set(slider,"AutomationName",L.Get("CsSens"));
        slider.ValueChanged+=(_,_)=>value.Text=((int)slider.Value).ToString();
        panel.Children.Add(slider);
        var recalculate = Button(L.Get("CsCalc"),async () =>
        {
            if (document==null || busy) return;
            int sensitivity=(int)slider.Value;
            await RunBusy(L.Get("CsCalc"),async token =>
            {
                var state=snapshot;
                var request=await Task.Run(()=>HistoryCodec.Restore(state),token);
                var updated=await SendCalculation("recalculate_divide_curves",request,token,
                    options:new { layerId=layer.Id,sensitivity,minLoopArea=Preferences.Current.MinimumLoopArea,
                                  islandAreaPercent=Preferences.Current.IslandAreaPercent });
                token.ThrowIfCancellationRequested();
                ApplyWorkspaceCurves(updated);
                MarkEdited(false); RefreshList();
            },allowEditing:true);
        });
        var linked=layer.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
            .Any(v=>v.SeamId is {} seam && !seam.StartsWith("divide-",StringComparison.Ordinal) || v.WeldId!=null || v.JunctionId is {} id &&
                !id.StartsWith("contact-",StringComparison.Ordinal));
        recalculate.Tag=(Func<bool>)(()=>!linked);
        calculationButtons.Add(new(recalculate));
        recalculate.IsEnabled=!busy && !linked;
        if(linked) recalculate.ToolTip=L.Get("CsLink");
        panel.Children.Add(recalculate);
    }

    private void EditLayerOutline(SourceLayer layer)
    {
        if (InteractionBlocked || layer.IsInitialImage || layer.LayerOutline is not {} outline) return;
        EditWorkspaceShape(layer, outline);
    }

    private RegionEditDomain workspaceDomain = RegionEditDomain.Vertices;

    private void AddSelectionModes(Panel panel, SourceLayer layer, BezierRegion defaultShape)
    {
        var bar = new WrapPanel { HorizontalAlignment=HorizontalAlignment.Center, Margin=new(0,6,0,0) };
        panel.Children.Add(bar);
        foreach (var (domain, label, icon) in new[] { (RegionEditDomain.Vertices,"SelAnc","anchorMode"),
                 (RegionEditDomain.Curves,"SelEdg","edgeMode"),
                 (RegionEditDomain.Loops,"SelLop","loopMode"), (RegionEditDomain.Elements,"SelElm","elementMode") })
        {
            var choice = new RadioButton
            {
                Style=(Style)FindResource("LayerFocusToggleStyle"), Width=68, Height=68,
                Content=SheetIcon.For(icon,48), IsChecked=workspaceDomain==domain
            };
            Identify(choice,L.Get(label));
            L.Set(choice,"ToolTip",L.Get(label));
            choice.Click += (_,_) =>
            {
                if (InteractionBlocked) return;
                workspaceDomain=domain;
                var shape=imageCanvas.DisplayedRegions.FirstOrDefault(r=>r.Region.Id==imageCanvas.ActiveRegionId &&
                    r.Region.LayerId==layer.Id && !r.ReferenceOnly)?.Region;
                EditWorkspaceShape(layer,defaultShape.IsReconstructionShape || domain==RegionEditDomain.Curves
                    ? defaultShape : shape ?? defaultShape);
                imageCanvas.Focus();
            };
            bar.Children.Add(choice);
        }
    }

    private void EditWorkspaceShape(SourceLayer layer, BezierRegion outline)
    {
        hideLayerGuides.IsChecked=false;
        editingPatchShape=outline.IsReconstructionShape ? outline.Id : null;
        if(outline.IsReconstructionShape && layer.Reconstructions.Find(p=>p.Effects.Any(f=>f.Shape==outline)) is {} attachment)
            attachment.ShowPoints=attachment.ShowRegions=true;
        else layer.ShowPoints=layer.ShowRegions=true;
        bool changedLayer = selectedLayerId != layer.Id || selectedFolderId != null;
        if (changedLayer || !outline.IsReconstructionShape) SelectLayerRow(layer);
        if (layer.IsLatent) isolate.IsChecked=true;
        if (mode == "Nodes") SetMode("Source");
        inspectParts = false;
        regionToggle.IsChecked = true;
        regionPoints.IsChecked = true;
        layer.ShowAlphaCutout = true;
        imageCanvas.SetEditDomain(pendingWorkspaceEdge!=null && !outline.IsFillerOutline?RegionEditDomain.Curves:workspaceDomain);
        UpdatePreview();
        if (changedLayer) { RefreshList(); RefreshInspector(); }
        if (outline.Contours.Count == 0 && workspaceDomain==RegionEditDomain.Vertices && CanEditWorkspaceGeometry)
        {
            var draft = new BezierRegion
            {
                Id = outline.Id, LayerId = layer.Id, IsAlpha = true,
                CacheKey = layer.Fingerprint, Contours = [new()]
            };
            var patch = layer.Reconstructions.FirstOrDefault(p=>p.Effects.Any(f=>f.Shape?.Id==outline.Id));
            var frame = patch==null ? new Rect(layer.Left, layer.Top, layer.Width, layer.Height) : new Rect(patch.Left,patch.Top,patch.Width,patch.Height);
            imageCanvas.BeginRegion(new(draft, frame, worker.Asset(patch?.Image ?? layer.Image)));
            L.Set(status, "Text", L.Get("AwIi80"));
        }
        else imageCanvas.SelectRegion(outline.Id);
        inspectorTabs.SelectedItem = EditingLayers?inspectorTab:curveEditorTab;
        RefreshRegionSelection();
    }

    private async Task EditFillerOutline(SourceLayer layer)
    {
        if (InteractionBlocked || layer.IsInitialImage || layer.LayerOutline is not {} outline) return;
        if (layer.FillerOutline == null)
        {
            if(!CanEditWorkspaceGeometry)return;
            layer.VectorSource ??= new LayerBacking
            {
                Image = layer.Image, Left = layer.Left, Top = layer.Top, Width = layer.Width, Height = layer.Height
            };
            layer.FillerOutline = Json.Decode<BezierRegion>(Json.Encode(outline));
            layer.FillerOutline.Id = "filler:" + layer.Id;
            layer.FillerIsSilhouette = layer.CastShadow == null;
            layer.FillerSettings = CommonSettings.Current.FillDefaults;
            foreach(var vertex in layer.FillerOutline.Contours.SelectMany(contour=>contour.Vertices))
            {
                vertex.SeamId=null;vertex.JunctionId=null;vertex.SeamReverse=false;
            }
            MarkEdited(false);
            EditWorkspaceShape(layer,layer.FillerOutline);
            await UpdateCurveCut(layer);
            return;
        }
        else outline = layer.FillerOutline;
        EditWorkspaceShape(layer, outline);
    }

    private async Task SimplifyLayerShape(SourceLayer layer, BezierRegion shape)
    {
        if (busy || document == null || layer.IsInitialImage) return;
        BezierRegion? simplified = null;
        await RunBusy(L.Get("SmAnch"), async token =>
        {
            simplified = await worker.Send<BezierRegion>("simplify_layer_shape", document, token:token,
                options:new { layerId=layer.Id, filler=shape.IsFillerOutline });
        });
        if (simplified == null) return;
        int Count(BezierRegion region) => region.Contours.Sum(c=>c.Vertices.Count);
        var before = Count(shape);
        var after = Count(simplified);
        if (after < before)
        {
            if (shape.IsFillerOutline) layer.FillerOutline=simplified;
            else layer.LayerOutline=simplified;
            MarkEdited(false);
            UpdateCanvasRegions();
            imageCanvas.SelectRegion(shape.Id);
            await UpdateCurveCut(layer);
        }
        L.Set(status,"Text",L.Format("SmDone",before,after));
    }

    private HistorySnapshot? curveBaseline;
    private CancellationTokenSource? activeCurveRender;
    private readonly HashSet<string> uncertainCurvePixels = [];
    private readonly HashSet<string> pendingFullFills = [], pendingGeometryEdits = [];
    private async Task UpdateCurveCut(SourceLayer layer, bool fullFill = false)
    {
        if (busy && curveRenderLayerId == null) return;
        if(fullFill)
        {
            if(layer.FillerOutline==null)return;
            pendingFullFills.Add(layer.Id);
            // Retry even if the last live preview failed. Its pending owners
            // are included in the replacement render below.
            ++fxRevision;Supersede(ref pixelCancellation);Supersede(ref previewCancellation);
            liveFailure=null;
        }
        else pendingGeometryEdits.Add(layer.Id);
        pendingCurveLayers.Remove(layer.Id);
        pendingCurveLayers.Insert(0, layer.Id);
        curveRenderRevision++;
        if (busy)
        {
            if (activeCurveRender != null) _ = activeCurveRender.CancelAsync();
            return;
        }

        curveRenderLayerId = layer.Id;
        bool published = false;
        try
        {
            await RunBusy(fullFill?L.Get("FsBusy"):L.Get("BlyRdr"), async token =>
            {
                while (true)
                {
                    // A drag has a transient preview. Publish final geometry only
                    // after the gesture has its own undo checkpoint.
                    while(imageCanvas.IsEditingRegion)await Task.Delay(20,token);
                    // History checkpoints keep an immutable copy of the committed
                    // geometry. Never hand the worker the editable UI objects.
                    long revision = curveRenderRevision;
                    var layerIds = pendingCurveLayers.ToArray();
                    var fullFillIds = pendingFullFills.ToArray();
                    var editedLayerIds = pendingGeometryEdits.ToArray();
                    var retryOwners = pendingFxOwners.ToArray();
                    var state = snapshot;
                    var request = await Task.Run(()=>HistoryCodec.Restore(state), token);
                    if(revision!=curveRenderRevision)continue;
                    using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);
                    activeCurveRender=attempt;
                    var target=document?.Layers.Find(l=>l.Id==layerIds[0]) is {} owner ? FillerTarget(owner) : null;
                    using var frames=target==null?null:new FillerFrames(this,target,imageCanvas.FillEditPoint,
                        ()=>!attempt.IsCancellationRequested && revision==curveRenderRevision && !imageCanvas.IsEditingRegion);
                    Document updated;
                    try
                    {
                        await Task.Delay(100,attempt.Token);
                        object? previous=null;
                        if (fullFillIds.Length==0 && curveBaseline is {} baseline)
                        {
                            var ids = layerIds.Except(uncertainCurvePixels).ToHashSet();
                            previous = await Task.Run(() => HistoryCodec.Restore(baseline).Layers
                                .Where(old => ids.Contains(old.Id) && old.LayerOutline != null)
                                .Select(old => new { layerId = old.Id, old.Image,
                                    frame = new[] { old.Left, old.Top, old.Width, old.Height }, outline = old.LayerOutline })
                                .ToArray(), attempt.Token);
                        }
                        updated=await SendCalculation(fullFillIds.Length>0?"recalculate_fill":"edit_layer_outline",request,attempt.Token,
                            new{layerId=layerIds[0],layerIds,previous,fullFillIds,editedLayerIds,retryOwners,
                            fillerPreview=frames?.Options},frames==null?null:frames.Receive);
                    }
                    catch(OperationCanceledException) when(!token.IsCancellationRequested && revision!=curveRenderRevision){continue;}
                    finally{activeCurveRender=null;}
                    token.ThrowIfCancellationRequested();

                    // A drag previews changes before creating its undo checkpoint.
                    // Keep the live geometry until that gesture has ended.
                    while (revision == curveRenderRevision && imageCanvas.IsEditingRegion)
                        await Task.Delay(25, token);
                    if (revision != curveRenderRevision) continue;

                    ApplyWorkspaceCurves(updated);
                    snapshot = CaptureSnapshot();
                    published = true;
                    if(fullFillIds.Length>0)
                    {
                        pendingFxOwners.ExceptWith(retryOwners);
                        L.Set(status,"Text",L.Get("FsDone"));
                    }
                    RefreshList();
                    if(frames?.Shown==true)
                    {
                        await imageCanvas.WaitForImagesAsync();
                        if(revision!=curveRenderRevision){published=false;continue;}
                    }
                    return;
                }
            }, allowEditing:true, waitForImages:false);
        }
        finally
        {
            if (published) uncertainCurvePixels.ExceptWith(pendingCurveLayers);
            else uncertainCurvePixels.UnionWith(pendingCurveLayers);
            curveBaseline = null;
            curveRenderLayerId = null;
            pendingCurveLayers.Clear();
            pendingFullFills.Clear();pendingGeometryEdits.Clear();
        }
        RefreshAnchorInspector();
    }

    private void AddProceduralFillerInspector(Panel panel, SourceLayer layer)
    {
        panel.Children.Add(Button(L.Get(layer.FillerOutline==null?"FsMake":"BlyFil"),()=>_=EditFillerOutline(layer)));
        var shapes=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        foreach(var (kind,label) in new[]{("circle","FpCirc"),("rectangle","FpRect"),("rounded_square","FpRndS")})
            shapes.Children.Add(Button(L.Get(label),()=>{
                if(busy)return;
                imageCanvas.BeginFillPlacement(kind,box=>_=InsertFillPrimitive(layer,kind,box));
                L.Set(status,"Text",L.Get("FpDrag"));
            },L.Get("FpDrag")));
        panel.Children.Add(shapes);
        if(layer.FillerOutline is not {} shape)return;
        var rebuild=Button(L.Get("FsCalc"),async ()=>await UpdateCurveCut(layer,fullFill:true));
        panel.Children.Add(rebuild);
        var settings=layer.FillerSettings ?? new FillerSettings();
        void SliderRow(string label,int minimum,int maximum,int value,Action<int> change)
        {
            var row=new DockPanel{Margin=new(0,5,0,0)};
            var number=Text(value.ToString(),12);DockPanel.SetDock(number,Dock.Right);row.Children.Add(number);
            row.Children.Add(Text(label,12));panel.Children.Add(row);
            var slider=new Slider{Minimum=minimum,Maximum=maximum,Value=value,TickFrequency=1,IsSnapToTickEnabled=true};
            Identify(slider,label);panel.Children.Add(slider);
            slider.ValueChanged+=(_,_)=>{
                if(document?.Layers.Contains(layer)!=true || busy && curveRenderLayerId==null)return;
                int next=(int)Math.Round(slider.Value);number.Text=next.ToString();
                layer.FillerSettings=settings;change(next);
                MarkEdited(false,"filler:"+layer.Id+":"+label);
                if(curveRenderLayerId!=null){_=UpdateCurveCut(layer);return;}
                pendingFxOwners.Add(layer.Id);long revision=++fxRevision;
                Supersede(ref pixelCancellation);Supersede(ref previewCancellation);
                imageCanvas.SetDraftPixels(null,null);liveFailure=null;
                pixelCancellation=new();
                latestPixels=FinalPixels(document!,snapshot,pendingFxOwners.ToArray(),revision,pixelCancellation.Token,layer);
            };
        }
        SliderRow("Sampling radius (px)",1,128,settings.SamplingRadius,v=>settings.SamplingRadius=v);
        SliderRow("Occluder clearance (px)",0,64,settings.DonorInset,v=>settings.DonorInset=v);
        SliderRow("Blur over distance (%)",0,300,settings.DistanceBlur,v=>settings.DistanceBlur=v);
        SliderRow("Cross blur (px)",0,128,settings.CrossBlur,v=>settings.CrossBlur=v);
        BuildFillerOptions(panel,shape);
    }

    private void BuildFillerOptions(Panel panel, BezierRegion shape)
    {
        var layer = document!.Layers.Single(candidate => candidate.Id == shape.LayerId);
        var picker = new ComboBox();
        Identify(picker,L.Get("BlyUnd"));
        L.Set(picker,"ToolTip",L.Get("BlyDon"));
        var none = L.With(new ComboBoxItem(), "Content", L.Get("BlyTrn"));
        picker.Items.Add(none);
        foreach (var child in document.Layers.Where(candidate => candidate.VectorParentId == layer.Id && candidate.CastShadow == null))
            picker.Items.Add(new ComboBoxItem { Tag = child.Id, Content = child.Name });
        picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            Equals(item.Tag, layer.FillOccluderId)) ?? none;
        picker.SelectionChanged += async (_, _) =>
        {
            if (!CanEditWorkspaceGeometry || picker.SelectedItem is not ComboBoxItem selected) return;
            layer.FillOccluderId = selected.Tag as string;
            MarkEdited(false);
            await UpdateCurveCut(layer);
        };
        if (layer.CastShadow == null)
        {
            panel.Children.Add(Text(L.Get("BlyUnd"),12));
            panel.Children.Add(picker);
        }
        var silhouette = new CheckBox { IsChecked = layer.FillerIsSilhouette };
        L.Set(silhouette,"Content",L.Get("BlySil"));
        silhouette.Click += async (_, _) =>
        {
            if (!CanEditWorkspaceGeometry) return;
            layer.FillerIsSilhouette = silhouette.IsChecked == true;
            MarkEdited(false);
            await UpdateCurveCut(layer);
        };
        if (layer.CastShadow == null) panel.Children.Add(silhouette);
        panel.Children.Add(Button(L.Get("BlyNof"),async () =>
        {
            if (!CanEditWorkspaceGeometry) return;
            pendingFullFills.Remove(layer.Id);
            layer.FillerOutline = null;
            layer.FillerSettings = null;
            layer.FillOccluderId = null;
            layer.FillerIsSilhouette = false;
            MarkEdited(false);
            await UpdateCurveCut(layer);
        }));
    }

    private TextBox LayerNameEditor(SourceLayer layer)
    {
        var name = new TextBox { Uid="LayerName", Tag=layer, IsReadOnly=layer.IsInitialImage, Text = layer.Name, BorderThickness=new(0), Padding=new(7,5,7,5) };
        Identify(name, L.Get("BlyNam"));
        L.Set(name, "ToolTip", L.Get("BlyNam"));
        name.LostKeyboardFocus += (_, _) =>
        {
            if (layer.IsInitialImage || document?.Layers.Contains(layer) != true) return;
            string value = name.Text.Trim();
            if (value.Length == 0 || value == layer.Name) { name.Text = layer.Name; return; }
            layer.Name = value;
            name.Text = value;
            graph.Rebuild();
            MarkEdited(false);
            RefreshList();
        };
        name.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) name.Text = layer.Name;
            else if (e.Key != Key.Enter) return;
            Keyboard.ClearFocus();
            e.Handled = true;
        };
        return name;
    }

    private void BuildLayerWorkspaceActions(SourceLayer layer)
    {
        inspector.Children.Add(LayerNameEditor(layer));
        if(layer.Reconstructions.Count>0)
            inspector.Children.Add(Text(L.Format("RcAtch",layer.Reconstructions.Count),12));
        var actions = new WrapPanel { Margin = new(0, 6, 0, 3) };
        if (!layer.IsInitialImage)
        {
            var edit = Button(L.Get("BlyEdt"), () => EditLayerOutline(layer), L.Get("BlyGeo"));
            edit.IsEnabled = !busy;
            edit.Margin = new(0, 0, 4, 4);
            actions.Children.Add(edit);
            var filler = Button(L.Get("BlyFil"), () => _=EditFillerOutline(layer), L.Get("BlyDon"));
            filler.IsEnabled = !busy;
            filler.Margin = new(0, 0, 4, 4);
            actions.Children.Add(filler);
        }
        if (layer.HasPixels)
        {
            var divide=Button(L.Get("DvCmd1"),()=>_=ChooseDivision(layer));
            divide.IsEnabled=CanDivide(layer);
            divide.Tag=(Func<bool>)(()=>CanDivide(layer));
            calculationButtons.Add(new(divide));
            actions.Children.Add(divide);
        }
        inspector.Children.Add(actions);
    }
}
