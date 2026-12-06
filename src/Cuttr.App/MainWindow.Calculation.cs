namespace Cuttr.App;

public partial class MainWindow
{
    private bool backgroundCalculation;
    private bool InteractionBlocked => busy && !backgroundCalculation;
    internal Func<string,Document,CancellationToken,Task<Document>>? CalculationRequestOverride;
    private readonly List<WeakReference<System.Windows.Controls.Button>> calculationButtons=[];

    private void UpdateCalculationButtons()
    {
        calculationButtons.RemoveAll(reference=>!reference.TryGetTarget(out _));
        foreach(var reference in calculationButtons)
            if(reference.TryGetTarget(out var button) && button.Tag is Func<bool> hasPrompts)
                button.IsEnabled=!busy && hasPrompts();
    }

    private async Task<Document> SendCalculation(string operation,Document request,CancellationToken token,object? options=null,
        Func<System.Text.Json.JsonElement,Task>? fillerFrame=null)
    {
        if(CalculationRequestOverride is {} send)return await send(operation,request,token);
        if(operation!="create_regions")return await worker.Send<Document>(operation,request,token:token,options:options,fillerFrame:fillerFrame);
        return new Document{SourceRegions=await worker.Send<List<BezierRegion>>(operation,request,token:token,options:options)};
    }

    // Compare only calculation inputs. Navigation, graph positions and names
    // must not invalidate a result, and shared prompt lists affect every source.
    private static string CalculationKey(Document doc,string layerId)
    {
        var layer=doc.Layers.Single(l=>l.Id==layerId);
        var ids=doc.Connections.Where(c=>c.LayerId==layerId).Select(c=>c.PromptListId).ToHashSet();
        return Json.Encode(new{layer.Id,layer.Image,layer.Fingerprint,layer.Left,layer.Top,layer.Width,layer.Height,layer.Cut,
            doc.Threshold,doc.SamResolution,doc.SplitIslands,doc.CapHoles,doc.ArtifactThreshold,doc.MinIslandAlpha,doc.CurveTolerance,doc.CurveMaxSpan,doc.MaskOutline,doc.MaskFeather,Preferences.Current.RegionOutline,
            collapse=CollapseOptions.From(doc),prompts=doc.PromptLists.Where(p=>ids.Contains(p.Id)).SelectMany(p=>p.Prompts).ToArray(),
            regions=doc.SourceRegions.Where(r=>r.LayerId==layerId),parts=doc.PartRegions.Where(r=>r.LayerId==layerId),
            adjustments=doc.MaskAdjustments.Where(a=>a.LayerId==layerId)});
    }

    private static void MergeRegions(List<BezierRegion> live,List<BezierRegion> result,string layerId,string? prompt=null)
    {
        bool Matches(BezierRegion r)=>r.LayerId==layerId && (prompt==null || r.IsAlpha || r.Prompt.Equals(prompt,StringComparison.OrdinalIgnoreCase));
        live.RemoveAll(r=>Matches(r));
        live.AddRange(result.Where(Matches));
    }

    private static IEnumerable<CutLayer> PreserveCutOrder(IEnumerable<CutLayer> updated,IReadOnlyList<CutLayer> previous)
    {
        var positions=new Dictionary<string,int>();
        for(int index=0;index<previous.Count;index++)
        {
            positions.TryAdd(previous[index].Id,index);
            positions.TryAdd(previous[index].CacheKey,index);
        }
        return updated.Select((cut,index)=>
            {
                bool known=positions.TryGetValue(cut.Id,out int position)||positions.TryGetValue(cut.CacheKey,out position);
                return (cut,index,known,position);
            })
            .OrderBy(item=>item.known?0:1).ThenBy(item=>item.known?item.position:item.index).ThenBy(item=>item.index).Select(item=>item.cut);
    }

    private void ApplyCalculatedOutput(Document request,Document result)
    {
        var live=document!;
        bool stale=false;
        foreach(var layer in live.Layers)
        {
            if(CalculationKey(live,layer.Id)!=CalculationKey(request,layer.Id)){stale=true;continue;}
            var previousResults=live.Results.Where(c=>c.LayerId==layer.Id).ToList();
            var previousOutputs=live.Outputs.Where(c=>c.LayerId==layer.Id).ToList();
            var previous=live.Results.Concat(live.Outputs).GroupBy(c=>c.Id).ToDictionary(g=>g.Key,g=>g.Last());
            foreach(var cut in result.Results.Concat(result.Outputs).Where(c=>c.LayerId==layer.Id))
            {
                cut.LayerName=layer.Name;
                if(previous.TryGetValue(cut.Id,out var old)){cut.Visible=old.Visible;cut.FolderId=old.FolderId;}
            }
            live.Results.RemoveAll(c=>c.LayerId==layer.Id);live.Results.AddRange(PreserveCutOrder(result.Results.Where(c=>c.LayerId==layer.Id),previousResults));
            live.Outputs.RemoveAll(c=>c.LayerId==layer.Id);live.Outputs.AddRange(PreserveCutOrder(result.Outputs.Where(c=>c.LayerId==layer.Id),previousOutputs));
            MergeRegions(live.SourceRegions,result.SourceRegions,layer.Id);
            MergeRegions(live.PartRegions,result.PartRegions,layer.Id);
            if(result.OutputBuilds.TryGetValue(layer.Id,out var build))live.OutputBuilds[layer.Id]=build;
            else live.OutputBuilds.Remove(layer.Id);
        }
        live.HasProcessed=true;live.OutputStale=stale;live.Metrics=result.Metrics;
    }
}
