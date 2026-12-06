using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Cuttr.App;

public partial class MainWindow
{
    private static readonly string[] ExtractionCommands=["PkgRig","PkgHed","PkgHar","PkgStr","PkgFac","PkgMth"];
    private sealed record RigResult(Document Document,string Id);
    private sealed record HairCutResult(Document Document,string Part,string Remainder,List<string> Elements,int Count);

    private async Task<string> ReviewExtractionImage(string image,string title,params RecipeChoice[] choices)
    {
        var bitmap=await Controls.ImageAssetCache.GetAsync(worker.Asset(image));
        var dialog=new Window{Owner=Shell,Title=title,Width=720,Height=580,
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        LicenseWindowParts.ApplyTheme(dialog);
        var layout=new DockPanel{Margin=new(12)};
        var actions=new WrapPanel();
        string? selected=null;
        foreach(var choice in choices)
            actions.Children.Add(Button(choice.Label,()=>{selected=choice.Id;dialog.DialogResult=true;}));
        var native=new CheckBox{Content="1:1",Margin=new(8)};
        actions.Children.Add(native);
        DockPanel.SetDock(actions,Dock.Bottom);layout.Children.Add(actions);
        var photo=new Image{Source=bitmap,Stretch=Stretch.Uniform};
        var scroll=new ScrollViewer{Content=photo,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        native.Click+=(_,_)=>{
            bool actual=native.IsChecked==true;
            photo.Width=actual?bitmap.PixelWidth:double.NaN;photo.Height=actual?bitmap.PixelHeight:double.NaN;
            scroll.VerticalScrollBarVisibility=scroll.HorizontalScrollBarVisibility=actual?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
        };
        layout.Children.Add(scroll);dialog.Content=layout;
        if(dialog.ShowDialog()!=true || selected==null)throw new OperationCanceledException();
        return selected;
    }

    private async Task<(Document Work,string Id)> ReviewHairPackage(Document work,string id,CancellationToken token,bool strandOnly=false)
    {
        SourceLayer Layer(string key)=>work.Layers.Single(l=>l.Id==key);
        async Task<HairCutResult> Cut(string owner,string label,string remainder,bool fork,int? index=null)
        {
            var input=RecipeMask(work,owner,label,L.Get("PkgHar"),allowSam:true);
            if(input.Find)input=await FindRecipeMask(work,owner,label,L.Get("PkgHar"),token);
            bool fill=fork || PickRecipeInput(L.Get("PkgHar"),L.Get("PkGapQ"),
                [new("fill",L.Get("PkGapF")),new("free",L.Get("PkFree"))])=="fill";
            var extension=fill?PickMaskFile(L.Get("PkgHar"),L.Get("PkGapF")):null;
            var cut=await worker.Send<HairCutResult>("hair_package_cut",work,token:token,options:new{
                layerId=owner,index,name=label,remainderName=remainder,mask=new{input.Path,input.Saved,input.RegionId},
                extension=extension==null?null:new{extension.Path}});
            if(cut.Elements.Count>1)
            {
                var targets=cut.Elements.Select(key=>new RecipeChoice(key,cut.Document.Layers.Single(l=>l.Id==key).Name)).ToList();
                cut=cut with{Remainder=PickRecipeInput(L.Get("PkgHar"),L.Get("PkNext"),targets)};
            }
            work=cut.Document;
            return cut;
        }
        async Task<string> Forks(string trunk,string motion)
        {
            var name=Layer(trunk).Name;
            int i=0;
            while(await ReviewExtractionImage(Layer(trunk).Image,name,
                new RecipeChoice("done",L.Get("PkKeep")),new RecipeChoice("fork",L.Get("PkFork")))=="fork")
            {
                var cut=await Cut(trunk,$"{name} fork {++i}",name,true);
                trunk=cut.Remainder;
            }
            Layer(trunk).HairMotion=motion;
            return trunk;
        }
        if(strandOnly)
        {
            id=await Forks(id,Layer(id).HairMotion??"movable");
            return (work,id);
        }
        for(int i=1;;i++)
        {
            var choice=await ReviewExtractionImage(Layer(id).Image,Layer(id).Name,
                new RecipeChoice("lock",L.Get("PkLock")),new RecipeChoice("fixed",L.Get("PkBase")),
                new RecipeChoice("movable",L.Get("PkLast")));
            if(choice!="lock")
            {
                if(Layer(id).IsInitialImage)
                {
                    work=await worker.Send<Document>("recipe_working_copy",work,options:new{layerId=id},token:token);
                    id=work.RecipeSteps![^1].Outputs.Single().Id;
                }
                id=await Forks(id,choice=="fixed"?"fixed":"movable");
                return (work,id);
            }
            var cut=await Cut(id,L.Get("PkLock"),$"Hair remainder {i}",false,i);
            await Forks(cut.Part,"movable");
            id=cut.Remainder;
        }
    }

    private async Task<(Document Work,string Id)> ReviewFacePackage(Document work,string id,CancellationToken token)
    {
        var sources=(from owner in work.Layers from patch in owner.Reconstructions
                     from fx in patch.Effects where fx.Kind=="reconstruction"
                     select (owner,patch,fx)).ToList();
        if(sources.Count==0)throw new InvalidDataException(L.Get("PkNeed"));
        var choices=sources.Select((s,i)=>new RecipeChoice(i.ToString(),
            $"{PatchReference(s.owner,s.patch).Name} · {s.fx.Id}")).ToList();
        var source=sources[int.Parse(PickRecipeInput(L.Get("PkgFac"),L.Get("PkBrow"),choices))];
        var reference=new ReconstructionSource(source.owner.Id,source.patch.Id,source.fx.Id,false);
        var preview=await worker.Send<LayerBacking>("reconstruction_source_preview",work,options:reference,token:token);
        await ReviewExtractionImage(preview.Image,L.Get("PkBrow"),new RecipeChoice("use",L.Get("ArUseM")));
        var left=PickMaskFile(L.Get("PkgFac"),L.Get("PkLeft"));
        var right=PickMaskFile(L.Get("PkgFac"),L.Get("PkRght"));
        var layer=work.Layers.Single(l=>l.Id==id);
        var brows=new{owner_id=source.owner.Id,attachment_id=source.patch.Id,effect_id=source.fx.Id,
            left=new{left.Path},right=new{right.Path}};
        work=await RunFaceStep(work,FacePreset(RecipeReference(work,layer),true),id,L.Get("PkgFac"),token,brows:brows);
        var step=work.RecipeSteps![^1];
        work=await worker.Send<Document>("extract_brows",work,token:token,options:new{folderId=step.BranchId,brows});
        return (work,step.Outputs.Single(o=>o.Role=="base").Id);
    }

    private async Task ChooseExtractionPackage(SourceLayer? source,string command)
    {
        if(source==null || source.IsLatent || !CanDivide(source))return;
        await RunBusy(L.Get(command),async token=>{
            var work=HistoryCodec.Restore(CaptureSnapshot());
            string id=source.Id;
            if(command!="PkgHar" && source.EyeSourceId!=null)throw new InvalidDataException(L.Get("PkEyes"));
            bool rawHair=command=="PkgHar" && PickRecipeInput(L.Get(command),L.Get("PkSrcQ"),
                [new("head",L.Get("PkHead")),new("hair",L.Get("PkSepH"))])=="head";
            if(command is "PkgRig" or "PkgHed" || rawHair)
            {
                bool detailedHead=true;
                if(command=="PkgRig")
                {
                    var choice=MessageBox.Show(Shell,L.Get("RigHdt"),L.Get(command),MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);
                    if(choice==MessageBoxResult.Cancel)throw new OperationCanceledException();
                    detailedHead=choice==MessageBoxResult.Yes;
                }
                var picker=new Microsoft.Win32.OpenFileDialog{Title=L.Get("RigPln"),Filter="JSON (*.json)|*.json"};
                if(picker.ShowDialog(Shell)!=true)throw new OperationCanceledException();
                bool digits=false;
                if(command=="PkgRig")
                {
                    if(MessageBox.Show(Shell,L.Get("RigMap"),L.Get(command),MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                    {
                        var preview=await worker.Send<string>("rig_plan",work,path:picker.FileName,options:new{layerId=id},token:token);
                        await ReviewExtractionImage(preview,L.Get("RigPln"),new RecipeChoice("use",L.Get("ArUseM")));
                    }
                    digits=MessageBox.Show(Shell,L.Get("RigDig"),L.Get(command),MessageBoxButton.YesNo)==MessageBoxResult.Yes;
                }
                string operation=rawHair?"rig_hair":command=="PkgRig"?"rig_figure":"rig_head";
                var rig=await worker.Send<RigResult>(operation,work,path:picker.FileName,
                    options:new{layerId=id,digits,detailedHead},token:token);
                (work,id)=(rig.Document,rig.Id);
            }
            else if(command=="PkgMth")
            {
                var picker=new Microsoft.Win32.OpenFileDialog{Title=L.Get("MthMap"),Filter=L.Get("BlyMfl")};
                if(picker.ShowDialog(Shell)!=true)throw new OperationCanceledException();
                var result=await worker.Send<RigResult>("detailed_mouth_extraction",work,path:picker.FileName,
                    options:new{layerId=id},token:token);
                (work,id)=(result.Document,result.Id);
            }
            else if(command is "PkgHar" or "PkgStr")(work,id)=await ReviewHairPackage(work,id,token,command=="PkgStr");
            else (work,id)=await ReviewFacePackage(work,id,token);
            token.ThrowIfCancellationRequested();
            document=work;
            var selected=work.Layers.Single(l=>l.Id==id);
            filter.Clear();SelectLayerRow(selected);
            foreach(var folder in FolderLineage(selected.FolderId))collapsedGroups.Remove(folder.Id);
            graph.Bind(work);MarkEdited(false);SetMode("Source");RefreshInspector();
        });
    }
}
