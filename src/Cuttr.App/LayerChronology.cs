namespace Cuttr.App;

// Display keys only. The document's layer and folder lists also control compositing.
internal sealed class LayerChronology
{
    private readonly Dictionary<string,(int Step,int Generation,int Position)> keys = [];
    internal (int Step,int Generation,int Position) Key(string id) => keys[id];

    internal LayerChronology(Document doc)
    {
        var layers=doc.Layers.ToDictionary(l=>l.Id);
        var births=new Dictionary<string,(int Step,int Position,string? Source)>();
        int stepIndex=0;
        foreach(var step in doc.RecipeSteps ?? [])
        {
            stepIndex++;
            for(int i=0;i<step.Outputs.Count;i++)
                births.TryAdd(step.Outputs[i].Id,(stepIndex,i,step.Target.OwnerId??step.Target.Id));
        }
        var original=doc.Layers.Select((l,i)=>(l.Id,i)).ToDictionary(t=>t.Id,t=>t.i);
        (int Step,int Generation,int Position) LayerKey(SourceLayer layer)
        {
            if(keys.TryGetValue(layer.Id,out var key))return key;
            bool recorded=births.TryGetValue(layer.Id,out var birth);
            var parents=new List<string>();
            if(layer.VectorParentId!=null)parents.Add(layer.VectorParentId);
            if(layer.MergeInputs!=null)parents.AddRange(layer.MergeInputs.Keys);
            if(layer.ReconstructionSource!=null)parents.Add(layer.ReconstructionSource.LayerId);
            if(recorded && birth.Source!=null && birth.Source!=layer.Id)parents.Add(birth.Source);
            var inputs=parents.Distinct().Where(layers.ContainsKey).Select(id=>LayerKey(layers[id])).ToList();
            int generation=inputs.Count==0?0:1+inputs.Max(k=>k.Generation);
            int step=Math.Max(recorded?birth.Step:0,inputs.Count==0?0:inputs.Max(k=>k.Step));
            return keys[layer.Id]=(step,generation,recorded?birth.Position:original[layer.Id]);
        }
        foreach(var layer in doc.Layers)LayerKey(layer);
        var members=doc.Layers.Where(l=>l.ParentId==null).ToLookup(l=>l.FolderId);
        var folders=doc.LayerFolders.Where(f=>f.Scope=="Source").ToLookup(f=>f.ParentFolderId);
        (int Step,int Generation,int Position) FolderKey(LayerFolder folder)
        {
            var earliest=members[folder.Id].Select(l=>keys[l.Id]).Concat(folders[folder.Id].Select(FolderKey))
                .DefaultIfEmpty((int.MaxValue,0,0)).Min();
            return keys[folder.Id]=folder.IsInitialImages?(-1,0,0):earliest;
        }
        foreach(var folder in folders[null])FolderKey(folder);
    }
}
