using System.Windows;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private sealed record PrimitiveResult(Document Document,string Anchor);

    private async Task InsertFillPrimitive(SourceLayer owner,string kind,Rect box)
    {
        if(busy || mode!="Source" || document?.Layers.Contains(owner)!=true || selectedLayerId!=owner.Id)return;
        PrimitiveResult? result=null;
        await RunBusy(L.Get("AdFill"),async token=>{
            result=await worker.Send<PrimitiveResult>("fill_shape_primitive",document,token:token,
                options:new{layerId=owner.Id,kind,bounds=new[]{box.Left,box.Top,box.Right,box.Bottom}});
            token.ThrowIfCancellationRequested();
            document=result.Document;
            graph.Bind(document);MarkEdited(false);SetMode("Source");
        });
        if(result==null || document!=result.Document)return;
        var updated=document.Layers.Single(l=>l.Id==owner.Id);
        var fill=updated.FillerOutline!;
        workspaceDomain=RegionEditDomain.Vertices;
        EditWorkspaceShape(updated,fill);
        var contour=fill.Contours.Single(c=>c.Vertices.Any(v=>v.Id==result.Anchor));
        imageCanvas.SelectElements(contour.Vertices);
        imageCanvas.Focus();
    }
}
