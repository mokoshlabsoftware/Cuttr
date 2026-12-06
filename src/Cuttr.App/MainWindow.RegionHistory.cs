namespace Cuttr.App;

public partial class MainWindow
{
    private void TrimRegionHistory()
    {
        var keep=new List<HistorySnapshot>();long bytes=0;
        var geometry=new HashSet<byte[]>();
        foreach(var entry in undo)
        {
            long added=entry.State.LongLength+entry.Geometry.Where(g=>!geometry.Contains(g)).Sum(g=>g.LongLength);
            if(keep.Count>0 && (keep.Count>=100 || bytes+added>128L*1024*1024))break;
            keep.Add(entry);bytes+=added;geometry.UnionWith(entry.Geometry);
        }
        undo.Clear();foreach(var entry in keep.AsEnumerable().Reverse())undo.Push(entry);
    }
    // Checkpoints share immutable compressed geometry; navigation, text and
    // visibility changes serialize only their small metadata.
    private HistorySnapshot CaptureSnapshot()
    {
        using var timing = UiPerformance.Measure("undo snapshot");
        return HistoryCodec.Capture(document);
    }
    private void Restore(HistorySnapshot value)
    {
        int position=document?.Layers.FindIndex(layer=>layer.Id==selectedLayerId)??-1;
        var old=document;
        var paintPatchId=PaintActive?inspectedPatch:null;
        var effectId=inspectedEffect;
        EndLiveRendering();
        document=HistoryCodec.Restore(value);
        if(paintPatchId!=null && document.Layers.Find(l=>l.Id==selectedLayerId)?.Reconstructions.Find(p=>p.Id==paintPatchId) is {} restoredPatch)
        {
            inspectedPatch=restoredPatch.Id;
            inspectedEffect=restoredPatch.Effects.Find(f=>f.Id==effectId)?.Id;
        }
        pendingWorkspaceEdge=null;
        if(EditingLayers && document!.Layers.All(layer=>layer.Id!=selectedLayerId))
            selectedLayerId=document.Layers.ElementAtOrDefault(Math.Max(0,Math.Min(position,document.Layers.Count-1)))?.Id;
        snapshot=value;dirty=true;graph.Bind(document);SetMode(document.Mode);
        var changed=document.Layers.Where(l=>l.VectorSource!=null && old?.Layers.Find(x=>x.Id==l.Id) is {} prior &&
            (Json.Encode(prior.Reconstructions)!=Json.Encode(l.Reconstructions) ||
             Json.Encode(prior.FillerSettings)!=Json.Encode(l.FillerSettings))).Select(l=>l.Id).ToArray();
        if(changed.Length>0)
        {
            pendingFxOwners.UnionWith(changed);pixelCancellation=new();
            latestPixels=FinalPixels(document,value,changed,++fxRevision,pixelCancellation.Token);
        }
    }
}
