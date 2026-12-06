using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cuttr.App;

public sealed record RecipeTarget(string Id, string Name, string Kind, RecipeMaskData? Mask=null,string? OwnerId=null,string? Role=null,RecipeMaskData? FillMask=null,List<RecipeMaskData>? JointFills=null);
public sealed record RecipeMaskData(string Png,int Left,int Top,int SourceWidth,int SourceHeight);

public sealed class RecipeStep
{
    public required string Operation { get; set; }
    public required RecipeTarget Target { get; set; }
    public List<RecipeTarget> Outputs { get; set; } = [];
    public List<RecipeTarget> Inputs { get; set; } = [];
    public string? FirstName { get; set; }
    public string? RemainderName { get; set; }
    public string? RemainderId { get; set; }
    public RecipeMaskData? RemainderFillMask { get; set; }
    public List<RecipeMaskData>? RemainderJointFills { get; set; }
    public string? BranchId { get; set; }
    public string? SourceEffectId { get; set; }
    public string? ReconstructionEffectId { get; set; }
    public string? SkinPrompt { get; set; }
    public RecipeMaskData? BrowSkinMask { get; set; }
    public RecipeStep? EyeStage { get; set; }
    public bool UseEffectMask { get; set; }
    public RecipeMaskData? Mask { get; set; }
    public double IslandAreaPercent { get; set; } = 5;
    public double MinLoopArea { get; set; } = 16;
    public bool SplitRemainder { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool FirstOnTop { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int AlphaMagnetPx { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public double OutlineExpansionPx { get; set; }
    public int? JointBlurPx { get; set; }
    public int? JointScalePercent { get; set; }
    public FillerSettings? FillDefaults { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool HairCut { get; set; }
    public LayerEffect? Effect { get; set; }
    public int Index { get; set; }
    public bool Recovered { get; set; }
}

internal sealed record LayerRecipe(string Format, int Version, List<RecipeStep> Steps, List<string>? StackOrder=null)
{
    internal const string FaceSkinPrompt="keep the missing areas empty with just skin color and no other details";
    internal static LayerRecipe From(Document doc)
    {
        List<RecipeStep> steps=[.. doc.RecipeSteps ?? []];
        var outputs=steps.SelectMany(step=>step.Outputs).Where(output=>output.Kind=="layer").Select(output=>output.Id).ToHashSet();
        var stack=new LayerStack(doc).Tree.SelectMany(node=>node.Layers()).Select(layer=>layer.Id).Where(outputs.Contains).ToList();
        return new("cuttr-layer-recipe",1,steps,stack.Count>0?stack:null);
    }

    internal static LayerEffect Parameters(LayerEffect effect) => new()
    {
        Id=effect.Id, Kind=effect.Kind, Visible=effect.Visible, Settings=new(effect.Settings)
    };

    internal static void RecordChanges(Document doc, RecipeTarget owner, List<LayerEffect> before, List<LayerEffect> after)
    {
        var steps=doc.RecipeSteps ??= [];
        void Record(string action, LayerEffect effect, int index) => steps.Add(new()
            {Operation=action, Target=owner, Effect=Parameters(effect), Index=index});
        foreach(var old in before.Where(e=>after.All(f=>f.Id!=e.Id)).ToList())
        {
            Record("remove",old,before.IndexOf(old));
            before.Remove(old);
        }
        for(int i=0;i<after.Count;i++)
        {
            var effect=after[i];
            int previous=before.FindIndex(e=>e.Id==effect.Id);
            if(previous<0)
            {
                Record("add",effect,i);
                before.Insert(i,effect);
                continue;
            }
            if(Json.Encode(before[previous])!=Json.Encode(Parameters(effect))) Record("edit",effect,i);
            if(previous==i)continue;
            Record("move",effect,i);
            before.RemoveAt(previous);
            before.Insert(i,effect);
        }
    }

    internal static LayerRecipe Read(string path)
    {
        using var stream=File.OpenRead(path);
        var recipe=JsonSerializer.Deserialize<LayerRecipe>(stream,Json.Options);
        if(recipe is not {Format:"cuttr-layer-recipe", Version:1, Steps.Count:>0})
            throw new InvalidDataException("Choose a version 1 Cuttr layer recipe with at least one step.");
        var produced=new HashSet<string>();
        var effects=new HashSet<(string,string)>();
        foreach(var s in recipe.Steps)
        {
            bool TargetValid(RecipeTarget? t)=>t!=null && !string.IsNullOrWhiteSpace(t.Id) &&
                !string.IsNullOrWhiteSpace(t.Name) && t.Kind is "layer" or "folder" or "group" or "reconstruction";
            if(s==null || !TargetValid(s.Target) || s.Outputs==null || s.Inputs==null)throw Invalid();
            if(s.Operation is "faceExtract" or "eyeDivision")
            {
                if(s.Target.Kind!="layer" || s.Outputs.Count==0 ||
                    !s.Outputs.All(t=>TargetValid(t) && t.Id!=s.Target.Id && t.Role!=null && produced.Add(t.Id)) ||
                    s.Outputs.Select(t=>t.Role).Distinct().Count()!=s.Outputs.Count ||
                    (s.BranchId!=null && !produced.Add(s.BranchId)))throw Invalid();
                if(s.Operation=="faceExtract")
                {
                    var roles=s.Outputs.Select(t=>t.Role).ToHashSet();
                    if(s.EyeStage is {} eye && (eye.Operation!="eyeDivision" || eye.Target.Id!=s.Target.Id ||
                        eye.EyeStage!=null || !roles.Contains("head:0") || !roles.Contains("eyeBranch")))throw Invalid();
                    if(!new[]{"ears","mouth","nose","base","patch"}.All(roles.Contains) ||
                        s.SkinPrompt!=FaceSkinPrompt || string.IsNullOrEmpty(s.ReconstructionEffectId))throw Invalid();
                    effects.Add((s.Outputs.Single(t=>t.Role=="patch").Id,s.ReconstructionEffectId));
                }
                else if(!s.Outputs.Any(t=>t.Role=="head:0"))throw Invalid();
                continue;
            }
            if(s.Operation=="workingCopy")
            {
                if(s.Target.Kind!="layer" || s.Outputs.Count!=1 || !TargetValid(s.Outputs[0]) || !produced.Add(s.Outputs[0].Id))throw Invalid();
                continue;
            }
            if(s.Operation=="extract")
            {
                if(s.Target.Kind!="reconstruction" || s.Outputs.Count!=1 || !TargetValid(s.Outputs[0]) ||
                    !produced.Add(s.Outputs[0].Id) || s.SourceEffectId==null || !effects.Contains((s.Target.Id,s.SourceEffectId)))throw Invalid();
                continue;
            }
            if(s.Operation is "mergeIslands" or "mergeDown")
            {
                if(s.Inputs is not {Count:>=2} || s.Outputs is not {Count:1} ||
                    !s.Inputs.All(t=>TargetValid(t) && t.Kind=="layer") || !TargetValid(s.Outputs[0]) ||
                    !produced.Add(s.Outputs[0].Id) || s.Operation=="mergeDown" && s.Inputs.Count!=2)throw Invalid();
                continue;
            }
            if(s.Operation is "divide" or "split" or "divideModel")
            {
                if(s.Target.Kind!="layer" || s.Outputs is not {Count:>=2} ||
                    !s.Outputs.All(t=>TargetValid(t) && t.Kind=="layer" && t.Id!=s.Target.Id && produced.Add(t.Id)) ||
                    (s.BranchId!=null && !produced.Add(s.BranchId)))throw Invalid();
                if(s.Operation=="divide" && (string.IsNullOrWhiteSpace(s.FirstName) || string.IsNullOrWhiteSpace(s.RemainderName) ||
                    s.IslandAreaPercent is <0 or >100 || s.MinLoopArea is <0 or >1_000_000))throw Invalid();
                if(s.RemainderId!=null && s.Outputs.All(o=>o.Id!=s.RemainderId))throw Invalid();
                continue;
            }
            if(s.Effect is not {} fx || string.IsNullOrWhiteSpace(fx.Id) || string.IsNullOrWhiteSpace(fx.Kind) ||
                fx.Shape!=null || s.Index is <0 or >=64)throw Invalid();
            var key=(s.Target.Id,fx.Id);
            if(!(s.Operation switch
            {
                "add"=>effects.Add(key), "edit" or "move"=>effects.Contains(key),
                "remove"=>effects.Remove(key), _=>false
            }))throw Invalid();
        }
        if(recipe.StackOrder is {} stack &&
            (stack.Any(id=>id==null || !produced.Contains(id)) || stack.Distinct().Count()!=stack.Count))
            throw Invalid();
        return recipe;
        static InvalidDataException Invalid()=>new("The recipe contains an invalid step or dependency.");
    }

    internal void Write(string path)
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type=>{
            if(type.Type!=typeof(RecipeStep))return;
            foreach(var field in type.Properties)
                field.ShouldSerialize=(obj,value)=>field.Name switch
                {
                    "inputs" or "outputs"=>value is List<RecipeTarget> {Count:>0},
                    "islandAreaPercent" or "minLoopArea"=>((RecipeStep)obj).Operation is "divide" or "divideModel",
                    "splitRemainder"=>((RecipeStep)obj).Operation is "divide" or "divideModel" or "eyeDivision",
                    "hairCut" or "firstOnTop"=>value is true,
                    "outlineExpansionPx"=>value is double expansion && expansion>0,
                    "alphaMagnetPx"=>value is int radius && radius>0,
                    "index"=>((RecipeStep)obj).Effect!=null, "useEffectMask"=>((RecipeStep)obj).Operation=="extract",
                    "recovered"=>value is true, _=>value!=null
                };
        });
        string temporary=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,Guid.NewGuid()+".tmp");
        var ids=Steps.SelectMany(step=>step.Outputs).Select(output=>output.Id).ToHashSet();
        var recipe=this with {StackOrder=StackOrder?.Where(ids.Contains).ToList()};
        try
        {
            using(var file=File.Create(temporary))
                JsonSerializer.Serialize(file,recipe,new JsonSerializerOptions(Json.Options)
                    {WriteIndented=true,TypeInfoResolver=resolver,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull});
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }
}
