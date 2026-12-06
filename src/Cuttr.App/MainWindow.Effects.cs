using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly HashSet<string> expandedFx=[];
    private string? editingPatchShape;
    private static readonly string[] PixelEffects=["ColorOverlay","GradientOverlay","Outline","Shadow","InnerLight","OuterLight","BoxBlur","Skew","Perspective","Pinch","LensBlur","selectiveColor","smartBlur","lattice"];
    internal static string EffectTitle(string kind)=>kind switch
    {
        "reconstruction"=>L.Get("FsReco"),"lattice"=>"Lattice FFD",
        _=>System.Text.RegularExpressions.Regex.Replace(char.ToUpperInvariant(kind[0])+kind[1..],"(?<=[a-z])(?=[A-Z])"," ")
    };
    private static LayerEffect? ReconstructionEffect(SourceLayer layer,string? id)=>id==null?null:
        layer.Reconstructions.SelectMany(p=>p.Effects).FirstOrDefault(f=>f.Shape?.Id==id);
    private static (string Id,List<LayerEffect> Stack) FxOwner(object target)=>target switch
    {
        SourceLayer l=>(l.Id,l.Effects),LayerFolder f=>(f.Id,f.Effects),ReconstructionAttachment p=>(p.Id,p.Effects),
        _=>throw new ArgumentException("Unknown effect owner")
    };
    private Button FxToggle(object owner)=>LayerIcon("fx","Show or hide effects",()=>
    {
        string id=FxOwner(owner).Id;if(!expandedFx.Add(id))expandedFx.Remove(id);RefreshList();
    });
    private void AddReconstructionRow(SourceLayer layer,ReconstructionAttachment patch,int depth)
    {
        var actions=new WrapPanel();
        actions.Children.Add(Eye(patch.Visible,"Reconstruction",()=>_=ChangeEffects(patch,()=>patch.Visible=!patch.Visible)));
        actions.Children.Add(FxToggle(patch));
        if(patch.Effects.FirstOrDefault(e=>e.Kind=="reconstruction") is {Shape:not null} fx)
        {
            foreach(var (kind,title,on) in new[]{("regions","Show reconstruction boundary",patch.ShowRegions),("points","Show reconstruction anchors",patch.ShowPoints),("lattice","Show lattice handles",patch.ShowLattice)})
                actions.Children.Add(OverlayButton(kind,title,on,()=>TogglePatchOverlay(layer,patch,fx,kind)));
            actions.Children.Add(LayerIcon("O","Edit reconstruction shape",()=>EditPatchShape(layer,patch,fx)));
        }
        var body=new StackPanel();
        body.Children.Add(actions);
        var label=new StackPanel{Orientation=Orientation.Horizontal};
        label.Children.Add(Thumbnail(patch.Image));label.Children.Add(Text("Reconstruction",11));body.Children.Add(label);
        LayerRow(patch,body,depth,"Reconstruction for "+layer.Name,patch.Visible);
        AddEffectRows(patch,depth+1);
    }
    private void AddEffectRows(object target,int depth)
    {
        var (id,stack)=FxOwner(target);
        if(!expandedFx.Contains(id))return;
        foreach(var fx in stack)
        {
            var row=new WrapPanel();
            void Move(LayerEffect moved,int index)=>_=ChangeEffects(target,()=>{stack.Remove(moved);stack.Insert(index,moved);});
            row.Children.Add(Eye(fx.Visible,EffectTitle(fx.Kind),()=>_=ChangeEffects(target,()=>fx.Visible=!fx.Visible)));
            var selector=Button(EffectTitle(fx.Kind),()=>EditEffect(target,fx));
            selector.Padding=new(3,0,3,0);
            Point origin=default;
            selector.PreviewMouseLeftButtonDown+=(_,e)=>origin=e.GetPosition(selector);
            selector.PreviewMouseMove+=(_,e)=>
            {
                if(e.LeftButton==MouseButtonState.Pressed && (e.GetPosition(selector)-origin).Length>SystemParameters.MinimumHorizontalDragDistance)
                    DragDrop.DoDragDrop(selector,new DataObject("Cuttr.Effect",fx),DragDropEffects.Move);
            };
            selector.AllowDrop=true;
            selector.Drop+=(_,e)=>
            {
                if(e.Data.GetData("Cuttr.Effect") is LayerEffect moved && moved!=fx && stack.Contains(moved))
                {Move(moved,stack.IndexOf(fx));e.Handled=true;}
            };
            row.Children.Add(selector);
            if(Preferences.Current.ShowEffectMiniValues && fx.Kind!="reconstruction")
            {
                AddMiniValue(row,target,fx);
                if(fx.Kind is "ColorOverlay" or "Outline" or "Shadow" or "InnerLight" or "OuterLight")
                {
                    string color=fx.Get("colorHex",fx.Kind is "InnerLight" or "OuterLight"?"#FFFFFFFF":"#FF000000");
                    var swatch=LayerIcon("","Choose effect color",()=>
                    {
                        if(EffectColorPicker.Pick(Shell,color) is {} picked)_=ChangeEffects(target,()=>fx.Set("colorHex",picked));
                    });
                    swatch.Content=new Border{Width=12,Height=12,BorderThickness=new(1),BorderBrush=B("TextBrush"),
                        Background=(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color)!};
                    row.Children.Add(swatch);
                }
            }
            int i=stack.IndexOf(fx);
            if(i>0)row.Children.Add(LayerIcon("↑","Move effect up",()=>Move(fx,i-1)));
            if(i+1<stack.Count)row.Children.Add(LayerIcon("↓","Move effect down",()=>Move(fx,i+1)));
            var remove=LayerIcon("×","Remove effect",()=>_=ChangeEffects(target,()=>stack.Remove(fx)));
            if(target is ReconstructionAttachment attachment && document!.Layers.Any(l=>
                l.ReconstructionSource is {} source && source.AttachmentId==attachment.Id && source.EffectId==fx.Id &&
                document.Layers.Any(owner=>owner.Id==source.LayerId && owner.Reconstructions.Contains(attachment))))
            {
                remove.IsEnabled=false;
                L.Set(remove,"ToolTip",L.Get("RxUsed"));
                ToolTipService.SetShowOnDisabled(remove,true);
            }
            row.Children.Add(remove);
            LayerRow(fx,row,depth,"Effect: "+EffectTitle(fx.Kind),(fx.Visible,i));
        }
        var add=LayerIcon("plus","Add effect",()=>{});
        add.HorizontalAlignment=HorizontalAlignment.Left;
        var menu=new ContextMenu();
        if(target is ReconstructionAttachment patch && stack.All(f=>f.Kind!="reconstruction"))
        {
            var item=new MenuItem{Header=EffectTitle("reconstruction")};
            item.Click+=async (_,_)=>await NewReconstructionEffect(patch);menu.Items.Add(item);
        }
        foreach(string kind in PixelEffects)
        {
            var item=new MenuItem{Header=EffectTitle(kind)};
            item.Click+=(_,_)=>EditEffect(target,new LayerEffect{Kind=kind},true);menu.Items.Add(item);
        }
        add.Click+=(_,_)=>{menu.PlacementTarget=add;menu.IsOpen=true;};
        add.Margin=new(depth*13,0,0,1);nextLayerRows.Add(new ListBoxItem{Content=add,Focusable=false});
    }
    private async Task NewReconstructionEffect(ReconstructionAttachment patch)
    {
        if(busy || document?.Layers.FirstOrDefault(l=>l.Reconstructions.Contains(patch)) is not {} layer)return;
        LayerEffect? effect=null;
        await RunBusy("Preparing reconstruction mask",async token=>
        {
            effect=await worker.Send<LayerEffect>("new_reconstruction_effect",document,token:token,
                options:new {layerId=layer.Id,attachmentId=patch.Id,outline=Preferences.Current.ReconstructionOutline,feather=Preferences.Current.ReconstructionFeather});
        },waitForImages:false);
        if(effect!=null)EditEffect(patch,effect,true);
    }
    private void AddMiniValue(Panel row,object target,LayerEffect fx)
    {
        (string key,double fallback,double min,double max) setting=fx.Kind switch
        {
            "reconstruction"=>("featherPx",2,0,64),"smartBlur"=>("radius",0,0,16),
            "OuterLight" or "Outline"=>("width",2,0,64),"LensBlur" or "Shadow" or "BoxBlur" or "InnerLight"=>("blur",2,0,128),
            "Skew"=>("skewX",0,-60,60),"Perspective"=>("perspectiveX",0,-.45,.45),"Pinch"=>("amount",.5,-1,1),
            "GradientOverlay" or "ColorOverlay"=>("opacity",1,0,1),_=>("",0,0,0)
        };
        var (key,fallback,min,max)=setting;
        if(key.Length==0)return;
        var value=fx.Get(key,fallback);
        var box=new TextBox{Width=36,Text=value.ToString("0.##"),ToolTip=key,Padding=new(2,0,2,0)};
        void Commit()
        {
            if(!double.TryParse(box.Text,out var n) || !double.IsFinite(n) || n<min || n>max){box.Text=value.ToString("0.##");return;}
            if(key is "radius" or "featherPx")n=Math.Round(n);
            if(n==value)return;
            value=n;_=ChangeEffects(target,()=>fx.Set(key,n));
        }
        box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Commit();}};
        box.LostKeyboardFocus+=(_,_)=>Commit();row.Children.Add(box);
    }
    private void EditEffect(object target,LayerEffect fx,bool add=false)
    {
        if(busy || document==null)return;
        if(target is ReconstructionAttachment patch && fx.Kind=="reconstruction")
        {
            if(add){_=AddAndInspect(patch,fx);return;}
            InspectReconstruction(patch,fx);return;
        }
        var draft=Json.Decode<LayerEffect>(Json.Encode(fx));
        string? asset=target switch {ReconstructionAttachment p=>p.Image, SourceLayer l when l.Kind!="group"=>l.EffectSourceImage??l.Image,
            _=>folderPixels.GetValueOrDefault(FxOwner(target).Id)?.Image};
        var editor=new LayerEffectWindow(draft,asset==null?null:worker.Asset(asset)){Owner=Shell};
        if(editor.ShowDialog()!=true)return;
        var list=FxOwner(target).Stack;
        _=ChangeEffects(target,()=>{if(add)list.Add(draft);else list[list.IndexOf(fx)]=draft;});
    }
    private async Task AddAndInspect(ReconstructionAttachment patch,LayerEffect fx)
    {
        await ChangeEffects(patch,()=>patch.Effects.Add(fx));
        var current=document?.Layers.SelectMany(l=>l.Reconstructions).FirstOrDefault(p=>p.Id==patch.Id);
        if(current?.Effects.FirstOrDefault(e=>e.Id==fx.Id) is {} added)InspectReconstruction(current,added);
    }
    private async Task ChangeEffects(object target,Action change)
    {
        if(document==null || busy)return;
        var owner=target as SourceLayer ?? document.Layers.FirstOrDefault(l=>target is ReconstructionAttachment p && l.Reconstructions.Contains(p));
        var reference=RecipeReference(document,target);
        var stack=FxOwner(target).Stack;
        var previousEffects=stack.Select(LayerRecipe.Parameters).ToList();
        void ChangeAndRecord()
        {
            change();
            LayerRecipe.RecordChanges(document!,reference,previousEffects,stack);
        }
        if(owner==null || owner.Kind=="group")
        {ChangeAndRecord();MarkEdited(false);RefreshList();UpdatePreview();return;}
        var previous=snapshot;
        await RunBusy("Rendering layer effects",async token=>
        {
            try
            {
                ChangeAndRecord();
                document=await worker.Send<Document>("edit_layer_effects",document,options:new{layerId=owner.Id},token:token);
                graph.Bind(document);MarkEdited(false);
            }
            catch { document=HistoryCodec.Restore(previous);graph.Bind(document);throw; }
            finally { RefreshList();RefreshInspector();UpdatePreview(); }
        },waitForImages:false);
    }

    private Dictionary<string,LayerBacking?> folderPixels=[];
    private string? folderRequestKey;
    private long folderGeneration;
    private IEnumerable<(string Id,bool Visible)> EffectAncestors(SourceLayer layer)
    {
        var root=layer;
        while(root.ParentId!=null && document!.Layers.Find(l=>l.Id==root.ParentId) is {} parent)
        {yield return (parent.Id,parent.Visible);root=parent;}
        foreach(var f in FolderLineage(root.FolderId))yield return (f.Id,f.Visible);
    }
    private bool VisibleInIsolation(SourceLayer layer)
    {
        if(selectedFolderId==null && selectedLayerId==layer.Id)return layer.Kind!="group";
        if(layer.IsLatent || !layer.Visible)return false;
        string? target=selectedFolderId??selectedLayerId;
        foreach(var ancestor in EffectAncestors(layer))
        {
            if(ancestor.Id==target)return true;
            if(!ancestor.Visible)return false;
        }
        return false;
    }
    private IEnumerable<ImageItem> CompositePreview(IEnumerable<SourceLayer> visible,bool isolated)
    {
        var doc=document!;
        var active=doc.LayerFolders.Where(f=>f.Effects.Any(e=>e.Visible)).Select(f=>f.Id)
            .Concat(doc.Layers.Where(l=>l.Kind=="group" && l.Effects.Any(e=>e.Visible)).Select(l=>l.Id)).ToHashSet();
        if(active.Count>0)
        {
            var key=Json.Encode(new {doc.StackOrder,folders=doc.LayerFolders.Select(f=>new{f.Id,f.ParentFolderId,f.Visible,f.Effects,f.IsRenderGroup}),
                layers=doc.Layers.Select(l=>new{l.Id,l.FolderId,l.ParentId,l.IsLatent,l.Visible,l.Image,l.Left,l.Top,l.Width,l.Height,fx=l.Kind=="group"?l.Effects:null})});
            if(key!=folderRequestKey){folderRequestKey=key;_=RenderFolders(doc,++folderGeneration);}
        }
        else if(folderRequestKey!=null){folderRequestKey=null;folderGeneration++;folderPixels.Clear();}
        var comparison=beforeEffects && comparisonDocument==doc && !OutputWorkspace ? beforeImages : null;
        var composites=comparison?.Folders??folderPixels;
        var rendered=new HashSet<string>();
        foreach(var layer in visible)
        {
            string? enclosing=null;
            if(!isolated || selectedFolderId!=null || layer.Id!=selectedLayerId)
            {
                foreach(var (id,_) in EffectAncestors(layer))
                {
                    if(active.Contains(id) && composites.ContainsKey(id))enclosing=id;
                    if(isolated && id==(selectedFolderId??selectedLayerId))break;
                }
            }
            if(enclosing!=null)
            {
                if(rendered.Add(enclosing) && composites[enclosing] is {} p)yield return new(worker.Asset(p.Image),new(p.Left,p.Top,p.Width,p.Height));
            }
            else if(layer.Kind!="group")yield return new(worker.Asset(comparison?.Layers.GetValueOrDefault(layer.Id)??layer.Image),new(layer.Left,layer.Top,layer.Width,layer.Height),Id:layer.Id);
        }
    }
    private async Task RenderFolders(Document doc,long generation)
    {
        try
        {
            await Task.Delay(60);
            if(generation!=folderGeneration)return;
            var request=Json.Decode<Document>(Json.Encode(doc));
            var images=await worker.Send<Dictionary<string,LayerBacking?>>("folder_composites",request,reportProgress:false);
            if(generation!=folderGeneration)return;
            folderPixels=images;UpdatePreview();if(OutputWorkspace)RefreshList();
        }
        catch(Exception ex){if(generation==folderGeneration)L.Set(status,"Text",ex.Message);}
    }
}
