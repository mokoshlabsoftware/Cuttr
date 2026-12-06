using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private string? selectedFolderId;
    private readonly Dictionary<string,BitmapImage> layerThumbnails=[];
    private Point? layerDragStart;
    private object? layerDragItem;
    private const string LayerDragFormat="Cuttr.LayerRow";
    private readonly Dictionary<object, (object Stamp, ListBoxItem Row)> cachedLayerRows = [];
    private List<object> nextLayerRows = [];
    private Document? layerRowsDocument;
    private bool listOutlineReady;
    private bool RowSelected(object tag) => tag switch
    {
        ReconstructionAttachment p => inspectedPatch==p.Id, LayerEffect e => inspectedEffect==e.Id,
        SourceLayer s when mode=="Art" => s.Id==artLayerId,
        SourceLayer s => inspectedPatch==null && selectedLayerId==s.Id && selectedOutputId==null && selectedFolderId==null,
        CutLayer c => selectedOutputId==c.Id, LayerFolder f => selectedFolderId==f.Id,
        string id => selectedLayerId==id && selectedOutputId==null && selectedFolderId==null, _ => false
    };
    private object RowStamp(object tag, int depth, object values) => (mode, depth, values, isolate.IsChecked==true && RowSelected(tag));
    private bool ReuseLayerRow(object tag, object stamp)
    {
        if (!cachedLayerRows.TryGetValue(tag, out var cached) || !Equals(cached.Stamp, stamp)) return false;
        nextLayerRows.Add(cached.Row); return true;
    }
    private void ReconcileLayerRows()
    {
        var retained = nextLayerRows.ToHashSet();
        for (int i=layerList.Items.Count-1; i>=0; i--) if (!retained.Contains(layerList.Items[i])) layerList.Items.RemoveAt(i);
        for (int i=0; i<nextLayerRows.Count; i++)
        {
            if (i<layerList.Items.Count && ReferenceEquals(layerList.Items[i],nextLayerRows[i])) continue;
            layerList.Items.Remove(nextLayerRows[i]); layerList.Items.Insert(i,nextLayerRows[i]);
        }
        foreach (var item in nextLayerRows.OfType<ListBoxItem>()) item.IsSelected=RowSelected(item.Tag);
        foreach (var key in cachedLayerRows.Where(p=>!retained.Contains(p.Value.Row)).Select(p=>p.Key).ToArray()) cachedLayerRows.Remove(key);
    }

    private IEnumerable<LayerFolder> FolderLineage(string? id)
    {
        while(id!=null && document?.LayerFolders.FirstOrDefault(folder=>folder.Id==id) is {} folder)
        {
            yield return folder;
            id=folder.ParentFolderId;
        }
    }
    private bool SourceFolderVisible(SourceLayer layer)=>FolderLineage(layer.FolderId).All(folder=>folder.Visible);
    private bool SourceInFolder(SourceLayer layer,string folder)
    {
        if(FolderLineage(layer.FolderId).Any(parent=>parent.Id==folder))return true;
        return layer.ParentId!=null && document!.Layers.FirstOrDefault(l=>l.Id==layer.ParentId) is {} parent && SourceInFolder(parent,folder);
    }
    private bool OutputIsVisible(CutLayer cut)=>cut.Visible && (document!.Layers.FirstOrDefault(l=>l.Id==cut.LayerId)?.OutputVisible??true) && (document.LayerFolders.FirstOrDefault(f=>f.Id==cut.FolderId)?.Visible??true);
    private bool OutputInIsolation(CutLayer cut)
    {
        if(selectedFolderId!=null)return cut.FolderId==selectedFolderId && cut.Visible;
        if(selectedOutputId!=null)return cut.Id==selectedOutputId;
        return cut.LayerId==selectedLayerId && cut.Visible && (document!.LayerFolders.FirstOrDefault(f=>f.Id==cut.FolderId)?.Visible??true);
    }
    private Button Eye(bool visible,string name,Action action,bool enabled=true)
    {
        var button=LayerIcon("",L.Concat((visible?L.Get("BGBJKd"):L.Get("D0HP8r")),name),action);
        button.Content=Controls.SheetIcon.For("eye");button.IsEnabled=enabled;
        if(!visible)button.Foreground=B("MutedBrush");
        if(!enabled)L.Set(button, "ToolTip", L.Get("D6vLr2"));
        return button;
    }
    private void SelectLayerRow(object value)
    {
        if(inspectedPatch!=null)LeaveEffectInspector();
        selectedFolderId=null;selectedOutputId=null;
        if(value is SourceLayer source)
        {
            selectedLayerId=source.Id;
            if(mode=="Nodes" && graph.SelectedNode!=source.Id)graph.Select(source.Id);
        }
        if(value is CutLayer cut){selectedLayerId=cut.LayerId;selectedOutputId=cut.Id;}
        if(value is string group)selectedLayerId=group;
        if(value is LayerFolder folder){selectedFolderId=folder.Id;selectedLayerId=folder.SourceLayerId;}
    }
    private void SelectOutputFromCanvas(string id)
    {
        if(InteractionBlocked)return;
        if(EditingLayers && document!.Layers.FirstOrDefault(l=>l.Id==id) is {} layer)
        {
            SelectLayerRow(layer);RefreshList();RefreshInspector();UpdatePreview();
            if(cachedLayerRows.TryGetValue(layer,out var item))layerList.ScrollIntoView(item.Row);
            return;
        }
        if(mode!="Output" || document?.Outputs.FirstOrDefault(c=>c.Id==id) is not{} cut)return;
        SelectLayerRow(cut);showMask=false;RefreshList();RefreshInspector();UpdatePreview();
        var row=layerList.Items.OfType<ListBoxItem>().FirstOrDefault(i=>i.Tag is CutLayer item && item.Id==id);
        if(row!=null)layerList.ScrollIntoView(row);
    }
    private void IsolateLayerRow(object value)
    {
        bool same=value switch {SourceLayer s=>selectedLayerId==s.Id && selectedOutputId==null && selectedFolderId==null,CutLayer c=>selectedOutputId==c.Id,LayerFolder f=>selectedFolderId==f.Id,string id=>selectedLayerId==id && selectedOutputId==null && selectedFolderId==null,_=>false};
        bool active=same && isolate.IsChecked==true;
        SelectLayerRow(value);isolate.IsChecked=!active;showMask=false;RefreshList();RefreshInspector();UpdatePreview();if(!active && focusOnIsolate.IsChecked==true)FitSelection();
    }
    private Image Thumbnail(string relative)
    {
        var path=worker.Asset(relative);
        var image = new Image{Width=26,Height=32,Stretch=Stretch.Uniform,Margin=new(2,0,6,0)};
        image.Loaded += async (_, _) =>
        {
            if (image.Source != null) return;
            try { image.Source = await ImageAssetCache.GetAsync(path, 48); }
            catch (Exception error) { App.LogException(error, "Loading layer thumbnail"); }
        };
        return image;
    }
    private void RefreshList()
    {
        using var timing = UiPerformance.Measure("list refresh");
        layerOrderViews.Visibility=EditingLayers && mode=="Source" ? Visibility.Visible : Visibility.Collapsed;
        creationLayersView.IsChecked=creationOrder;
        stackLayersView.IsChecked=!creationOrder;
        listedStack=null;
        if(document==null){layerList.Items.Clear();cachedLayerRows.Clear();return;}
        if (!ReferenceEquals(layerRowsDocument,document)) { cachedLayerRows.Clear();layerRowsDocument=document; }
        rebuilding=true;
        try
        {
            nextLayerRows=[];string search=filter.Text.Trim();
            listOutlineReady=ShowingOutlined && OutlinePreviewReady;
            bool Match(string text)=>text.Contains(search,StringComparison.OrdinalIgnoreCase);
            if(mode=="Art")
            {
                foreach(var art in document.Layers.Where(l=>l.IsInitialImage && l.Kind!="group" && Match(l.Name)))
                {
                    var stamp=RowStamp(art,0,(art.Name,art.Thumbnail));
                    if(ReuseLayerRow(art,stamp))continue;
                    var row=new StackPanel{Orientation=Orientation.Horizontal};
                    row.Children.Add(Thumbnail(art.Thumbnail));row.Children.Add(new TextBlock{Text=art.Name,VerticalAlignment=VerticalAlignment.Center});
                    LayerRow(art,row,0,art.Name,stamp);
                }
            }
            else if(OutputWorkspace)AddOutputWorkspaceRows(search);
            else if(EditingLayers && !creationOrder)AddStackRows(search);
            else if(mode=="Output")
            {
                foreach(var source in document.Layers.AsEnumerable().Reverse())
                {
                    var results=document.Results.Where(r=>r.LayerId==source.Id && r.Status!="Artifact").ToList();
                    var folders=document.LayerFolders.Where(f=>f.Scope=="Output" && f.SourceLayerId==source.Id).ToList();
                    if(results.Count==0 && folders.Count==0)continue;
                    if(!Match(source.Name) && !results.Any(r=>Match(r.Prompt)) && !folders.Any(f=>Match(f.Name)))continue;
                    AddFolderRow(source.Id,source.Name,source.OutputVisible,results.Count(r=>r.Status=="Ready"),0,()=>{source.OutputVisible=!source.OutputVisible;MarkEdited(false);RefreshList();UpdatePreview();});
                    if(collapsedGroups.Contains(source.Id) && search.Length==0)continue;
                    foreach(var folder in folders)
                    {
                        var members=results.Where(r=>r.FolderId==folder.Id).ToList();
                        if(!Match(source.Name) && !Match(folder.Name) && !members.Any(r=>Match(r.Prompt)))continue;
                        AddFolderRow(folder,folder.Name,folder.Visible,members.Count,1,()=>_=SetFolderVisible(folder,!folder.Visible));
                        if(!collapsedGroups.Contains(folder.Id) || search.Length>0)
                            foreach(var cut in members.AsEnumerable().Reverse().Where(r=>Match(source.Name)||Match(folder.Name)||Match(r.Prompt)))AddCutRow(cut,2);
                    }
                    foreach(var cut in results.AsEnumerable().Reverse().Where(r=>r.FolderId==null && (Match(source.Name)||Match(r.Prompt))))AddCutRow(cut,1);
                }
                if(document.Results.Count==0 && document.LayerFolders.All(f=>f.Scope!="Output"))nextLayerRows.Add(Text(L.Get("D6J39U"),12,"MutedBrush"));
                else if(nextLayerRows.Count==0 && search.Length==0 && document.Metrics?.ArtifactLayers>0)nextLayerRows.Add(Text(L.Get("C1FIk2"),12,"MutedBrush"));
            }
            else
            {
                var chronology=EditingLayers && creationOrder ? new LayerChronology(document) : null;
                bool SourceMatches(SourceLayer layer)=>Match(layer.Name)||document.Layers.Where(l=>l.ParentId==layer.Id).Any(SourceMatches);
                void AddSourceTree(SourceLayer layer,int depth,bool parentMatches=false)
                {
                    if(!parentMatches && !SourceMatches(layer))return;
                    if(chronology!=null)depth=Math.Max(depth,chronology.Key(layer.Id).Generation+1);
                    if(layer.Kind=="group")
                    {
                        var children=document.Layers.Where(l=>l.ParentId==layer.Id).Reverse().ToList();
                        if(chronology!=null)children=children.OrderBy(l=>chronology.Key(l.Id)).ToList();
                        AddFolderRow(layer,layer.Name,layer.Visible,children.Count,depth,()=>_=SetSourceVisibility(layer,!layer.Visible));
                        if(EditingLayers)AddEffectRows(layer,depth+1);
                        if(!collapsedGroups.Contains(layer.Id) || search.Length>0)foreach(var child in children)AddSourceTree(child,depth+1,parentMatches||Match(layer.Name));
                    }
                    else
                    {
                        AddSourceRow(layer,depth);
                        if(EditingLayers)
                        {
                            AddEffectRows(layer,depth+1);
                            foreach(var patch in layer.Reconstructions)
                                AddReconstructionRow(layer,patch,depth+1);
                        }
                    }
                }
                var folders=document.LayerFolders.Where(f=>f.Scope=="Source").ToLookup(f=>f.ParentFolderId);
                var members=document.Layers.Where(l=>l.ParentId==null).ToLookup(l=>l.FolderId);
                bool FolderMatches(LayerFolder folder)=>Match(folder.Name) || members[folder.Id].Any(SourceMatches) || folders[folder.Id].Any(FolderMatches);
                void AddFolderTree(LayerFolder folder,int depth,bool parentMatches=false)
                {
                    if(!parentMatches && !FolderMatches(folder))return;
                    AddFolderRow(folder,folder.Name,folder.Visible,members[folder.Id].Count()+folders[folder.Id].Count(),depth,()=>_=SetFolderVisible(folder,!folder.Visible));
                    if(EditingLayers)AddEffectRows(folder,depth+1);
                    if(collapsedGroups.Contains(folder.Id) && search.Length==0)return;
                    bool matchChildren=parentMatches || Match(folder.Name);
                    AddMembers(folder.Id,depth+1,matchChildren);
                }
                void AddMembers(string? folderId,int depth,bool matchChildren)
                {
                    IEnumerable<object> rows=folders[folderId].Cast<object>().Concat(members[folderId].Reverse());
                    if(chronology!=null)
                        rows=rows.OrderBy(row=>chronology.Key(row is LayerFolder f?f.Id:((SourceLayer)row).Id));
                    foreach(var row in rows)
                        if(row is LayerFolder child)AddFolderTree(child,depth,matchChildren);
                        else AddSourceTree((SourceLayer)row,depth,matchChildren);
                }
                AddMembers(null,0,false);
            }
            foreach(var button in layerEditButtons)button.IsEnabled=!busy && document!=null && !OutputWorkspace;
            ReconcileLayerRows();
        }
        finally{rebuilding=false;}
        UpdateControls();
    }
    private ListBoxItem LayerRow(object tag,UIElement content,int depth,string label,object stamp)
    {
        var frame=new Border{Child=content,BorderBrush=B("BorderBrush"),BorderThickness=new(1),Padding=new(3),Margin=new(depth*13,0,0,0)};
        var item=L.With(new ListBoxItem{Tag=tag,Padding=new(2),Margin=new(0,1,0,1)}, "Content", frame);Identify(item,label);
        nextLayerRows.Add(item);cachedLayerRows[tag]=(stamp,item);
        if(OutputWorkspace || mode=="Art" || tag is LayerEffect or ReconstructionAttachment)return item;
        item.ContextMenu=LayerRowMenu(tag);
        item.AllowDrop=true;
        void ResetDropCue(){frame.BorderBrush=B("BorderBrush");frame.BorderThickness=new(1);}
        item.DragOver+=(_,e)=>
        {
            if(!e.Data.GetDataPresent(LayerDragFormat))return;
            var dragged=e.Data.GetData(LayerDragFormat);bool valid=CanDropLayer(dragged,tag);
            e.Effects=valid?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;
            ResetDropCue();
            if(valid && (listedStack!=null || dragged is CutLayer && tag is CutLayer || dragged is SourceLayer && tag is SourceLayer))
            {
                bool before=e.GetPosition(item).Y<item.ActualHeight/2;
                frame.BorderBrush=B("AccentBrush");frame.BorderThickness=before?new(1,3,1,1):new(1,1,1,3);
            }
        };
        item.DragLeave+=(_,_)=>ResetDropCue();
        item.Drop+=async (_,e)=>
        {
            ResetDropCue();
            if(!e.Data.GetDataPresent(LayerDragFormat))return;
            var dragged=e.Data.GetData(LayerDragFormat);e.Handled=true;
            if(listedStack!=null)
            {
                MoveInStack(dragged,tag,e.GetPosition(item).Y<item.ActualHeight/2);
                return;
            }
            bool? before=tag is CutLayer or SourceLayer?e.GetPosition(item).Y<item.ActualHeight/2:null;
            await MoveLayerTo(dragged,tag,before);
        };
        return item;
    }
    private void AddFolderRow(object tag,string name,bool visible,int count,int depth,Action toggle)
    {
        string id=tag switch {LayerFolder f=>f.Id,SourceLayer s=>s.Id,string s=>s,_=>""};
        var stamp=RowStamp(tag,depth,(name,visible,count,collapsedGroups.Contains(id)));
        if(ReuseLayerRow(tag,stamp))return;
        var row=new DockPanel{MinHeight=46};
        var actions=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(actions,Dock.Top);row.Children.Add(actions);
        bool collapsed=collapsedGroups.Contains(id);
        Action fold=()=>{if(!collapsedGroups.Add(id))collapsedGroups.Remove(id);RefreshList();};
        actions.Children.Add(FolderFoldIcon(collapsed,name,fold));
        if(EditingLayers && tag is LayerFolder or SourceLayer)actions.Children.Add(FxToggle(tag));
        actions.Children.Add(Eye(visible,name,toggle));
        actions.Children.Add(LayerIcon(isolate.IsChecked==true && (selectedFolderId==id || (selectedLayerId==id && selectedOutputId==null))?"◆":"◇",L.Concat(L.Get("Bu36Uf"),name),()=>IsolateLayerRow(tag)));
        var glyph=LayerIcon(collapsed?AppIcons.FolderClosed:AppIcons.FolderOpen,L.Get("D2NZbi"),fold);
        glyph.Width=26;glyph.Height=26;glyph.FontSize=16;glyph.Margin=new(0,0,2,0);glyph.Foreground=B("AccentBrush");glyph.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetHelpText(glyph,(collapsed?"Expand ":"Collapse ")+name);row.Children.Add(glyph);
        var text=Text($"{name}  ·  {count}",11,"AccentBrush");L.Set(text, "ToolTip", name);text.VerticalAlignment=VerticalAlignment.Center;text.TextWrapping=TextWrapping.NoWrap;text.TextTrimming=TextTrimming.CharacterEllipsis;text.Opacity=visible?1:.5;row.Children.Add(text);
        if(tag is LayerFolder {IsInitialImages:true}) glyph.Foreground=text.Foreground=Brushes.DodgerBlue;
        LayerRow(tag,row,depth,"Folder: "+name,stamp);
    }
    private Button FolderFoldIcon(bool collapsed,string name,Action action)
    {
        var button=LayerIcon(collapsed ? AppIcons.Folded : AppIcons.Expanded,L.Get("D2NZbi"),action);
        button.FontSize=16;button.Width=22;button.Tag=collapsed?"Collapsed":"Expanded";
        AutomationProperties.SetHelpText(button,(collapsed?"Expand ":"Collapse ")+name);
        return button;
    }
    private DockPanel PixelRow(object tag,string name,string subtitle,bool visible,bool effective,string? thumbnail,Action toggle,bool enabled=true)
    {
        bool latent=tag is SourceLayer{IsLatent:true};
        var row=new DockPanel{MinHeight=54};
        var actions=new WrapPanel{Margin=new(0,0,0,3)};DockPanel.SetDock(actions,Dock.Top);row.Children.Add(actions);
        if(!latent)actions.Children.Add(Eye(visible,name,toggle,enabled));
        bool selected=tag is CutLayer c?selectedOutputId==c.Id:tag is SourceLayer s && selectedLayerId==s.Id && selectedFolderId==null;
        actions.Children.Add(LayerIcon(isolate.IsChecked==true && selected?"◆":"◇",L.Concat(L.Get("Bu36Uf"),name),()=>IsolateLayerRow(tag)));
        if(tag is SourceLayer source)
        {
            if(!EditingLayers)actions.Children.Add(AlphaCutoutToggle(source));
            else
            {
                actions.Children.Add(OverlayButton("regions","Show layer boundaries",source.ShowRegions,()=>ToggleLayerOverlay(source,true)));
                actions.Children.Add(OverlayButton("points","Show layer anchors",source.ShowPoints,()=>ToggleLayerOverlay(source,false)));
            }
            if(EditingLayers && !source.IsInitialImage)
            {
                if(source.LayerOutline!=null)
                {
                    actions.Children.Add(LayerIcon("O",L.Get("BlyEdt"),()=>EditLayerOutline(source)));
                    actions.Children.Add(LayerIcon("F",L.Get("BlyFil"),()=>_=EditFillerOutline(source)));
                }
                actions.Children.Add(FxToggle(source));
            }
        }
        if(tag is CutLayer merged && merged.MergedIds?.Count>=2)actions.Children.Add(MergedLayerIcon());
        if(thumbnail!=null)row.Children.Add(Thumbnail(thumbnail));
        var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Opacity=effective || latent?1:.5};
        var title=Text(name,11,latent?Appearance.LatentLayerBrush:enabled?"TextBrush":"WarningBrush");L.Set(title, "ToolTip", name);title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;labels.Children.Add(title);
        var detail=Text(subtitle,9,"MutedBrush");L.Set(detail, "ToolTip", subtitle);detail.TextWrapping=TextWrapping.NoWrap;detail.TextTrimming=TextTrimming.CharacterEllipsis;labels.Children.Add(detail);row.Children.Add(labels);return row;
    }
    private bool HasAlphaCutout(SourceLayer layer)=>EditingLayers
        ? layer.LayerOutline?.Contours.Any(c=>c.Vertices.Count>=3)==true
        : document!.SourceRegions.Any(r=>r.LayerId==layer.Id && r.IsAlpha && !r.IsRejected && !r.Deleted && r.Contours.Any(c=>c.Vertices.Count>=3));

    private Button OverlayButton(string kind,string tip,bool on,Action change)
    {
        var b=LayerIcon(kind,tip,change);
        if(on){b.Background=B("HighlightFill");b.Foreground=B("HighlightInk");}else b.Foreground=B("MutedBrush");
        return b;
    }
    private void ToggleLayerOverlay(SourceLayer source,bool regions)
    {
        if(regions)source.ShowRegions=!source.ShowRegions;else source.ShowPoints=!source.ShowPoints;
        MarkEdited(false);RefreshList();UpdateCanvasRegions();
    }
    private ToggleButton AlphaCutoutToggle(SourceLayer layer)
    {
        var toggle=new ToggleButton
        {
            Uid="AlphaCutoutToggle",Style=(Style)FindResource("LayerFocusToggleStyle"),
            Width=22,Height=21,Margin=new(0,0,3,0),IsChecked=layer.ShowAlphaCutout,
            IsEnabled=HasAlphaCutout(layer)
        };

        toggle.FontSize=16;
        toggle.Content=Controls.SheetIcon.For("regions");
        var tip=L.Format(toggle.IsEnabled?(layer.ShowAlphaCutout?"AlpHid":"AlpSho"):"AlpWat",layer.Name);
        L.Set(toggle,"ToolTip",tip);Identify(toggle,L.Format("AlpViw",layer.Name));L.Set(toggle,"AutomationHelp",tip);
        ToolTipService.SetShowOnDisabled(toggle,true);
        toggle.Click+=(_,_)=>
        {
            layer.ShowAlphaCutout=toggle.IsChecked==true;
            if(layer.ShowAlphaCutout)regionToggle.IsChecked=true;
            MarkEdited(false);RefreshList();UpdateCanvasRegions();
            if(EditingLayers && layer.ShowAlphaCutout && selectedLayerId==layer.Id && layer.LayerOutline is {} outline)
                imageCanvas.SelectRegion(outline.Id);
        };
        return toggle;
    }

    private FrameworkElement MergedLayerIcon()
    {
        var drawing=new Controls.SheetIcon{Kind="merge"};
        drawing.SetResourceReference(Border.BackgroundProperty,"ControlIconInk");
        var tip=L.Get("LMrgIc");
        var icon=new Border{Uid="MergedLayerIcon",Width=20,Height=20,Margin=new(0,0,3,0),
            Background=B("ControlBrush"),BorderBrush=B("BorderBrush"),BorderThickness=new(1),Child=drawing,Cursor=Cursors.Help};
        L.Set(icon,"ToolTip",tip);L.Set(icon,"AutomationName",tip);L.Set(icon,"AutomationHelp",tip);return icon;
    }
    private void AddSourceRow(SourceLayer layer,int depth)
    {
        var freshness=LayerRegionFreshness(layer);
        var stamp=RowStamp(layer,depth,(layer.Name,layer.Cut,layer.Visible,layer.IsLatent,LayerIsVisible(layer),layer.Thumbnail,freshness,layer.ShowAlphaCutout,layer.ShowRegions,layer.ShowPoints,HasAlphaCutout(layer)));
        if(ReuseLayerRow(layer,stamp))return;
        var subtitle=EditingLayers
            ? layer.IsLatent?L.Get("LtRow0"):freshness==RegionFreshness.NoPrompts?"":RegionFreshnessText(freshness)
            : L.Concat(layer.Cut?L.Get("CZozUE"):L.Get("AxUpm4")," · ",RegionFreshnessText(freshness));
        var row=PixelRow(layer,layer.Name,subtitle,layer.Visible,LayerIsVisible(layer),layer.Thumbnail,()=>_=SetSourceVisibility(layer,!layer.Visible));
        LayerRow(layer,row,depth,"Layer: "+layer.Name,stamp);
    }
    private void AddCutRow(CutLayer result,int depth)
    {
        var cut=document!.Outputs.FirstOrDefault(c=>c.Id==result.Id);
        var stamp=RowStamp(result,depth,(cut,result.Label,result.Status,result.IsUnlabeled,result.MergedIds?.Count??0,result.RemovedPixels,result.Confidence,
            cut?.Visible,cut!=null && OutputIsVisible(cut),cut==null?null:DisplayCut(cut)?.Image,ShowingOutlined,listOutlineReady));
        if(ReuseLayerRow(result,stamp))return;
        var subtitle=result.IsUnlabeled?L.Get("As0FQK"):result.Status=="Shared"?L.Get("Dvfbs7"):result.Status!="Ready"?L.Get("ByiUIP"):
            result.RemovedPixels>0?L.Format("C0XRK2", result.Confidence):L.Format("DwFC1S", result.Confidence);
        if(ShowingOutlined && cut!=null && !cut.IsUnlabeled)subtitle=listOutlineReady?L.Get("Cz2RyY"):L.Get("Dgkaox");
        var row=PixelRow(result,result.Label,subtitle,cut?.Visible??false,cut!=null && OutputIsVisible(cut),cut==null?null:DisplayCut(cut)?.Image,()=>
        {
            if(cut==null)return;cut.Visible=!cut.Visible;result.Visible=cut.Visible;MarkEdited(false);RefreshList();UpdatePreview();
        },cut!=null);
        LayerRow(result,row,depth,"Cut: "+result.LayerName+" / "+result.Label,stamp);
    }

    private bool ShowFolderInspector()
    {
        if(document?.LayerFolders.FirstOrDefault(f=>f.Id==selectedFolderId) is not {} folder)return false;
        if(folder.IsInitialImages){inspector.Children.Add(Text(folder.Name,16));return true;}
        var heading=new DockPanel();
        var help=HelpIcon(L.Get("AAnVfc"));
        DockPanel.SetDock(help,Dock.Right);heading.Children.Add(help);
        heading.Children.Add(Text(L.Get("AtRh3Y"),16,"AccentBrush"));inspector.Children.Add(heading);
        var name=L.With(new TextBox{Margin=new(0,10,0,10)}, "Text", folder.Name);Identify(name,L.Get("CTHvJz"));
        name.TextChanged+=(_,_)=>{folder.Name=name.Text;MarkEdited(false);RefreshList();};inspector.Children.Add(name);
        inspector.Children.Add(Button(L.Get("ALm8ql"),()=>_=RemoveLayerFolder()));return true;
    }
    private LayerFolder? CreateLayerFolder(SourceLayer? member=null, bool focusName=false)
    {
        if(document==null || busy || OutputWorkspace || member?.IsInitialImage==true)return null;
        string scope=mode=="Output"?"Output":"Source";
        string? source=scope=="Output"?selectedLayerId??document.Layers.FirstOrDefault()?.Id:null;
        string? parent=EditingLayers?(member==null?selectedFolderId:member.FolderId):null;
        if(document.LayerFolders.Any(f=>f.Id==parent && f.IsInitialImages))parent=null;
        var folder=new LayerFolder{Scope=scope,SourceLayerId=source,ParentFolderId=parent};
        var existing=document.LayerFolders.Where(f=>f.ParentFolderId==parent).Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);int n=2;
        while(existing.Contains(folder.Name))folder.Name="New folder "+n++;
        document.LayerFolders.Add(folder);
        if(EditingLayers && member is {ParentId:null} && document.Layers.Contains(member))
            member.FolderId=folder.Id;
        SelectLayerRow(folder);
        foreach(var ancestor in FolderLineage(parent))collapsedGroups.Remove(ancestor.Id);
        if(source!=null)collapsedGroups.Remove(source);
        MarkEdited(false);RefreshList();RefreshInspector();UpdatePreview();inspectorTabs.SelectedItem=inspectorTab;
        if(focusName && inspector.Children.OfType<TextBox>().FirstOrDefault() is {} name)
        {
            name.Focus();name.SelectAll();
        }
        return folder;
    }
    private async Task ChangeFolderStructure(Action edit)
    {
        if(document==null || busy)return;
        var previous=Json.Encode(document);bool committed=false;
        edit();
        if(mode!="Output" && document.SourcePsd!=null)
        {
            try
            {
                await RunBusy(L.Get("DOkVfL"),async token=>{var result=await worker.Send<System.Text.Json.JsonElement>("preview",document,token:token);document.SourcePreview=result.GetProperty("image").GetString();committed=true;});
            }
            finally{if(!committed){document=Json.Decode<Document>(previous);graph.Bind(document);RefreshList();RefreshInspector();}}
            if(!committed)return;
        }
        MarkEdited(false);RefreshList();RefreshInspector();UpdatePreview();
    }
    private Task SetFolderVisible(LayerFolder folder,bool visible)
    {
        if(!EditingLayers)return ChangeFolderStructure(()=>folder.Visible=visible);
        if(!InteractionBlocked){folder.Visible=visible;MarkEdited(false);RefreshList();UpdatePreview();}
        return Task.CompletedTask;
    }
    private async Task RemoveLayerFolder()
    {
        if(OutputWorkspace)return;
        var folder=document?.LayerFolders.FirstOrDefault(f=>f.Id==selectedFolderId);
        if(folder==null || folder.IsInitialImages){L.Set(status, "Text", L.Get("AH5Rwk"));return;}
        await ChangeFolderStructure(()=>
        {
            foreach(var source in document!.Layers.Where(l=>l.FolderId==folder.Id))source.FolderId=folder.ParentFolderId;
            foreach(var child in document.LayerFolders.Where(f=>f.ParentFolderId==folder.Id))child.ParentFolderId=folder.ParentFolderId;
            foreach(var cut in document.Results.Concat(document.Outputs).Where(l=>l.FolderId==folder.Id))cut.FolderId=null;
            document.LayerFolders.Remove(folder);selectedFolderId=null;
        });
    }
    private bool IsInitialRow(object? value) => value is LayerFolder { IsInitialImages:true } ||
        value is SourceLayer layer && (layer.IsInitialImage || document!.LayerFolders.Any(f=>f.IsInitialImages && f.Id==layer.FolderId));

    private bool CanMoveLayer(object value,object? destination)
    {
        if(busy || OutputWorkspace || IsInitialRow(value) || IsInitialRow(destination))return false;
        if(value is SourceLayer source)
        {
            if(EditingLayers && destination is SourceLayer target)
                return false;
            return source.ParentId==null && (destination==null || destination is LayerFolder{Scope:"Source"});
        }
        if(EditingLayers && value is LayerFolder{Scope:"Source"} folder)
            return destination==null || destination is LayerFolder{Scope:"Source"} parent &&
                FolderLineage(parent.Id).All(ancestor=>ancestor.Id!=folder.Id);
        if(value is CutLayer cut)return destination==null ||
            destination is LayerFolder{Scope:"Output"} f && f.SourceLayerId==cut.LayerId ||
            destination is string id && id==cut.LayerId ||
            destination is CutLayer target && target.Id!=cut.Id && target.LayerId==cut.LayerId &&
                document!.Outputs.Any(c=>c.Id==cut.Id) && document.Outputs.Any(c=>c.Id==target.Id);
        return false;
    }
    private static void ReorderLayer<T>(List<T> layers,T moving,T target,bool beforeInPanel)
    {
        int movingIndex=layers.IndexOf(moving);if(movingIndex<0 || !layers.Contains(target))return;
        layers.RemoveAt(movingIndex);
        int targetIndex=layers.IndexOf(target);
        // Lists are displayed top-to-bottom in reverse raster order. Dropping
        // above a row therefore inserts after it in the bottom-to-top model.
        layers.Insert(beforeInPanel?targetIndex+1:targetIndex,moving);
    }
    private static void ReorderCut(List<CutLayer> cuts,string movingId,string targetId,bool beforeInPanel)
    {
        if(cuts.FirstOrDefault(c=>c.Id==movingId) is {} moving && cuts.FirstOrDefault(c=>c.Id==targetId) is {} target)
            ReorderLayer(cuts,moving,target,beforeInPanel);
    }
    private Task MoveLayerTo(object value,object? destination,bool? beforeInPanel=null)
    {
        if(!CanMoveLayer(value,destination))return Task.CompletedTask;
        return ChangeFolderStructure(()=>
        {
            string? id=(destination as LayerFolder)?.Id;
            if(value is SourceLayer source)
            {
                if(destination is SourceLayer targetLayer)
                {
                    source.FolderId=targetLayer.FolderId;
                    ReorderLayer(document!.Layers,source,targetLayer,beforeInPanel??true);
                }
                else source.FolderId=id;
            }
            if(value is LayerFolder folder)folder.ParentFolderId=id;
            if(value is CutLayer cut && destination is CutLayer target)
            {
                foreach(var entry in document!.Results.Concat(document.Outputs).Where(c=>c.Id==cut.Id))entry.FolderId=target.FolderId;
                ReorderCut(document.Results,cut.Id,target.Id,beforeInPanel??true);
                ReorderCut(document.Outputs,cut.Id,target.Id,beforeInPanel??true);
                if(target.FolderId!=null)collapsedGroups.Remove(target.FolderId);
            }
            else if(value is CutLayer moved)
                foreach(var entry in document!.Results.Concat(document.Outputs).Where(c=>c.Id==moved.Id))entry.FolderId=id;
            foreach(var ancestor in FolderLineage(id))collapsedGroups.Remove(ancestor.Id);
        });
    }
    private CutLayer? LayerBelow(string? id)
    {
        if(document?.Outputs.FirstOrDefault(c=>c.Id==id) is not{} selected)return null;
        var siblings=document.Outputs.Where(c=>c.LayerId==selected.LayerId && c.FolderId==selected.FolderId).ToList();
        int index=siblings.FindIndex(c=>c.Id==selected.Id);
        return index>0?siblings[index-1]:null;
    }
    private bool CanMergeLayerDown(string? id=null)=>!busy && !EditingLayers && mode=="Output" &&
        document is {HasProcessed:true,OutputStale:false} && LayerBelow(id??selectedOutputId)!=null;
    private async Task MergeLayerDown(string? id=null)
    {
        id??=selectedOutputId;
        if(!CanMergeLayerDown(id) || document?.Outputs.FirstOrDefault(c=>c.Id==id) is not{} selected || LayerBelow(id) is not{} below)return;
        var selectedLabel=selected.Label;var belowLabel=below.Label;
        Document? merged=null;var request=Json.Decode<Document>(Json.Encode(document));
        await RunBusy(L.Get("LMrgPr"),async token=>
        {
            merged=await worker.Send<Document>("merge_outputs",request,token:token,options:new{selectedId=selected.Id,belowId=below.Id});
        });
        if(merged==null)return;
        document=merged;graph.Bind(document);selectedLayerId=selected.LayerId;selectedOutputId=selected.Id;selectedFolderId=null;showMask=false;
        outlinedKey=failedOutlineKey=null;outlinedCuts.Clear();layerThumbnails.Clear();
        MarkEdited(false);RefreshList();RefreshInspector();UpdatePreview();
        if(ShowingOutlined)await RefreshOutlinePreview();
        L.Set(status,"Text",L.Format("LMrgOk",selectedLabel,belowLabel));
    }
    private bool HandleLayerShortcut(Key key,ModifierKeys modifiers)
    {
        if(key!=Key.E || modifiers!=ModifierKeys.Control || (!EditingLayers && mode!="Output"))return false;
        if(CanMergeLayerDown())_=MergeLayerDown();
        return true;
    }
    private ContextMenu LayerRowMenu(object value)
    {
        var menu=new ContextMenu();
        AddMenu(menu,L.Get("ARzSgB"),()=>IsolateLayerRow(value));
        if(!IsInitialRow(value) && EditingLayers && value is SourceLayer{ParentId:null} member)
            AddMenu(menu,L.Get("BlyFld"),()=>CreateLayerFolder(member,focusName:true),whenIdle:true);
        else if(EditingLayers && value is LayerFolder{IsInitialImages:false})
            AddMenu(menu,L.Get("BlySub"),()=>{SelectLayerRow(value);CreateLayerFolder(focusName:true);},whenIdle:true);
        else if(!IsInitialRow(value))
            AddMenu(menu,L.Get("AP9XQd"),()=>{SelectLayerRow(value);CreateLayerFolder(focusName:true);},whenIdle:true);
        if(EditingLayers && value is SourceLayer{Kind:not "group"} layer)
        {
            if (!layer.IsInitialImage) AddMenu(menu,L.Get("BlyEdt"),()=>EditLayerOutline(layer),whenIdle:true);
            var divide=AddMenu(menu,L.Get("DvCmd1"),()=>_=ChooseDivision(layer));
            menu.Opened+=(_,_)=>divide.IsEnabled=CanDivide(layer);
            var multi=AddMenu(menu,L.Get("MpCmd1"),()=>_=ChooseModelDivision(layer));
            menu.Opened+=(_,_)=>multi.IsEnabled=!layer.IsLatent && CanDivide(layer);
            var eyes=AddMenu(menu,L.Get("AyeDiv"),()=>_=ChooseEyeDivision(layer));
            menu.Opened+=(_,_)=>eyes.IsEnabled=!layer.IsLatent && CanDivide(layer);
            var face=AddMenu(menu,L.Get("AxFace"),()=>_=ChooseFaceExtract(layer));
            menu.Opened+=(_,_)=>face.IsEnabled=!layer.IsLatent && CanDivide(layer);
            foreach(var command in ExtractionCommands)
            {
                var entry=AddMenu(menu,L.Get(command),()=>_=ChooseExtractionPackage(layer,command));
                menu.Opened+=(_,_)=>entry.IsEnabled=!layer.IsLatent && CanDivide(layer);
            }
        }
        if(value is CutLayer mergeCut)
        {
            var merge=L.With(L.With(new MenuItem{},"Header",L.Get("LMrgDn")),"InputGestureText","Ctrl+E");
            merge.Click+=(_,_)=>{SelectLayerRow(mergeCut);_=MergeLayerDown(mergeCut.Id);};
            menu.Opened+=(_,_)=>merge.IsEnabled=CanMergeLayerDown(mergeCut.Id);menu.Items.Add(merge);
        }
        if(value is LayerFolder {IsInitialImages:false} folder)
        {
            if(EditingLayers && folder.Scope=="Source")
            {
                var renderGroup=AddMenu(menu,L.Get("StGrp1"),()=>
                {
                    if(busy)return;
                    folder.IsRenderGroup=!folder.IsRenderGroup;
                    MarkEdited(false);RefreshList();UpdatePreview();
                },whenIdle:true);
                renderGroup.IsCheckable=true;
                menu.Opened+=(_,_)=>renderGroup.IsChecked=folder.IsRenderGroup;
            }
            AddMenu(menu,L.Get("C7YuEB"),()=>{SelectLayerRow(folder);RefreshInspector();inspectorTabs.SelectedItem=inspectorTabs.Items.OfType<TabItem>().First(t=>t!=layersTab);});
            AddMenu(menu,L.Get("ALm8ql"),()=>{SelectLayerRow(folder);_=RemoveLayerFolder();});
        }
        if(value is SourceLayer or CutLayer || EditingLayers && value is LayerFolder{Scope:"Source"})
        {
            var move=L.With(new MenuItem{}, "Header", L.Get("AOMe8v"));
            // Rows outlive folder edits; resolve destinations when their menu opens.
            menu.Opened+=(_,_)=>
            {
                move.Items.Clear();
                foreach(var target in document!.LayerFolders.Where(f=>CanMoveLayer(value,f)))
                    AddMenuTo(move,string.Join(" / ",FolderLineage(target.Id).Reverse().Select(folder=>folder.Name)),()=>_=MoveLayerTo(value,target));
                AddMenuTo(move,L.Get("APLCxr"),()=>_=MoveLayerTo(value,null));move.IsEnabled=CanMoveLayer(value,null);
            };
            menu.Items.Add(move);
        }
        return menu;
    }
    private static void AddMenuTo(MenuItem parent,string label,Action action){var item=L.With(new MenuItem{}, "Header", label);item.Click+=(_,_)=>action();parent.Items.Add(item);}
    private void InitializeLayerRowDrag()
    {
        layerList.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            layerDragStart=null;layerDragItem=null;
            if(OutputWorkspace)return;
            DependencyObject? current=e.OriginalSource as DependencyObject;
            while(current!=null && current is not ListBoxItem){if(current is ButtonBase)return;current=VisualTreeHelper.GetParent(current);}
            layerDragItem=(current as ListBoxItem)?.Tag;layerDragStart=e.GetPosition(layerList);
        };
        layerList.PreviewMouseMove+=(_,e)=>
        {
            if(e.LeftButton!=MouseButtonState.Pressed || layerDragStart is not Point start || layerDragItem==null)return;
            var point=e.GetPosition(layerList);
            if(Math.Abs(point.X-start.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(point.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var item=layerDragItem;layerDragStart=null;layerDragItem=null;
            if(!IsInitialRow(item) && (CanMoveLayer(item,null) || (EditingLayers && item is SourceLayer)))
                DragDrop.DoDragDrop(layerList,new DataObject(LayerDragFormat,item),DragDropEffects.Move);
        };
        layerList.PreviewMouseLeftButtonUp+=(_,_)=>{layerDragStart=null;layerDragItem=null;};
        layerList.LostMouseCapture+=(_,_)=>{layerDragStart=null;layerDragItem=null;};
    }
}
