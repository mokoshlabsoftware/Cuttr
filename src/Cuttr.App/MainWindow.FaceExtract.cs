using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Cuttr.App;

public partial class MainWindow
{
    private static readonly string[] FaceFeatures = ["ears","mouth","nose"];
    private const string FaceBase = "head no eyes no mouth no ears";

    private RecipeStep FacePreset(RecipeTarget source, bool includeEyes)
    {
        static RecipeTarget Output(string name, string role, string kind="layer", string? owner=null) =>
            new(Guid.NewGuid().ToString("N"),name,kind,OwnerId:owner,Role:role);
        RecipeStep? eyeStage=null;
        if(includeEyes)
        {
            var head=Output("head no eyes","head:0");
            var outputs=new List<RecipeTarget>{Output("Eyes","eyes"),head,Output("head no eyes","headFolder","folder")};
            foreach(var side in new[]{"EYE_L","EYE_R"})
            {
                outputs.Add(Output(side,side,"folder"));
                foreach(var name in new[]{"sclera","retina","pupil","glint","eyelash_down","eyelash_up","eyelid_down","eyelid_up"})
                    outputs.Add(Output(name,side+"."+name));
            }
            eyeStage=new(){Operation="eyeDivision",SplitRemainder=true,Target=source,Outputs=outputs,BranchId=Guid.NewGuid().ToString("N")};
        }
        var features=FaceFeatures.Select(name=>Output(name,name)).ToList();
        var retained=Output(FaceBase,"base");
        features.AddRange([retained,Output("Skin fill reconstruction","patch","reconstruction",retained.Id)]);
        if(eyeStage!=null)
        {
            features.AddRange(eyeStage.Outputs);
            features.Add(new(eyeStage.BranchId!,source.Name,"folder",Role:"eyeBranch"));
        }
        return new(){Operation="faceExtract",AlphaMagnetPx=CommonSettings.Current.AlphaMagnetPx,
            OutlineExpansionPx=CommonSettings.Current.OutlineExpansionPx,FillDefaults=CommonSettings.Current.FillDefaults,Target=source,Outputs=features,EyeStage=eyeStage,BranchId=Guid.NewGuid().ToString("N"),
            SkinPrompt=LayerRecipe.FaceSkinPrompt,ReconstructionEffectId=Guid.NewGuid().ToString("N")};
    }

    private bool IncludeEyeDivision(string title) => PickRecipeInput(title,L.Get("AxFrom"),
        [new("full",L.Get("AxFull")),new("cut",L.Get("AxCutH"))])=="full";

    private void AddDraftFacePreset()
    {
        if(!viewingDraft || draftRecipe==null || recipeGraph?.Target is not {Kind:"layer"} target)return;
        try
        {
            var step=FacePreset(target,target.Role!="head:0" && IncludeEyeDivision(L.Get("AxFace")));
            RememberDraft();
            draftRecipe.Steps.Add(step);
            RefreshRecipe();
            recipeGraph.SelectTarget(target.Id,step);
        }
        catch(OperationCanceledException) { }
    }

    private async Task<Document> RunFaceStep(Document work,RecipeStep step,string id,string title,CancellationToken token,bool bundled=false,object? brows=null)
    {
        if(step.Operation=="eyeDivision")
        {
            string? path=null;
            var saved=step.Mask;
            if(saved==null || !bundled && PickRecipeInput(title,L.Get("AyeMap"),
                [new("saved",L.Get("DcbkMP")),new("file",L.Get("DvPng1"))])=="file")
            {
                var picker=new OpenFileDialog{Title=L.Get("AyeMap"),Filter=L.Get("BlyMfl")};
                if(projectPath!=null)
                {
                    picker.InitialDirectory=Path.GetDirectoryName(projectPath);
                    var adjacent=Path.ChangeExtension(projectPath,".eyes.png");
                    if(File.Exists(adjacent))picker.FileName=adjacent;
                }
                if(picker.ShowDialog(Shell)!=true)throw new OperationCanceledException();
                path=picker.FileName;saved=null;
            }
            var result=await worker.Send<EyeDivisionResult>("divide_eyes",work,path:path,token:token,
                options:new {layerId=id,recipeMask=saved,step.SplitRemainder,
                    requireEyelids=step.Outputs.Any(o=>o.Name=="eyelid_up")});
            return result.Document;
        }
        bool useSaved=FaceFeatures.All(name=>step.Outputs.Single(p=>p.Role==name).Mask!=null) &&
            PickRecipeInput(title,L.Get("AxMask"),[new("saved",L.Get("DcbkMP")),new("review",L.Get("AxChck"))])=="saved";
        if(step.EyeStage is {} eyes)
        {
            work=await RunFaceStep(work,eyes,id,title,token,bundled:true);
            id=work.RecipeSteps![^1].Outputs.Single(p=>p.Role=="head:0").Id;
        }
        var masks=new List<object>();
        foreach(var name in FaceFeatures)
        {
            var saved=step.Outputs.Single(p=>p.Role==name).Mask;
            var mask=useSaved ? new MaskInput(Saved:saved) : saved==null ? await FindRecipeMask(work,id,name,title,token) :
                RecipeMask(work,id,name,title,saved,true);
            if(mask.Find)mask=await FindRecipeMask(work,id,name,title,token);
            masks.Add(new{name,mask.Path,mask.RegionId,mask.Saved});
        }
        return await worker.Send<Document>("face_extract",work,options:new{layerId=id,masks,bundleEyes=step.EyeStage!=null,
            brows,step.BrowSkinMask,step.OutlineExpansionPx,step.AlphaMagnetPx,step.FillDefaults},token:token);
    }

    private async Task ChooseFaceExtract(SourceLayer? source)
    {
        if(source==null || source.IsLatent || !CanDivide(source))return;
        await RunBusy(L.Get("AxFace"),async token=>{
            var work=document!;
            var step=FacePreset(RecipeReference(work,source),source.EyeSourceId==null && IncludeEyeDivision(L.Get("AxFace")));
            work=await RunFaceStep(work,step,source.Id,L.Get("AxFace"),token);
            var id=work.RecipeSteps![^1].Outputs.Single(p=>p.Role=="base").Id;
            token.ThrowIfCancellationRequested();
            document=work;
            var selected=work.Layers.Single(l=>l.Id==id);
            filter.Clear();SelectLayerRow(selected);
            foreach(var folder in FolderLineage(selected.FolderId))collapsedGroups.Remove(folder.Id);
            graph.Bind(work);MarkEdited(false);SetMode("Source");RefreshInspector();
        });
    }
}
