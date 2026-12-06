namespace Cuttr.App;

// Seam IDs identify a single canonical cubic; directed contour copies are the
// renderer's materialization. All edits are synchronized before the undo commit.
internal static class SharedRegionGeometry
{
    internal static void Synchronize(IReadOnlyList<BezierRegion> regions,string? activeId)
    {
        var active=regions.FirstOrDefault(r=>r.Id==activeId);
        if(active==null || active.IsAlpha)return;
        active.CollapseEvidenceOwnership=false;
        var layer=regions.Where(r=>r.LayerId==active.LayerId && !r.Deleted).ToArray();
        static IEnumerable<(BezierVertex A,BezierVertex B)> Edges(BezierRegion r)=>r.Contours.SelectMany(c=>c.Vertices.Select((v,i)=>(v,c.Vertices[(i+1)%c.Vertices.Count])));
        static double[] Curve(BezierVertex a,BezierVertex b)=>a.SeamReverse?
            [b.X,b.Y,b.InX,b.InY,a.OutX,a.OutY,a.X,a.Y]:[a.X,a.Y,a.OutX,a.OutY,b.InX,b.InY,b.X,b.Y];
        static void Apply(BezierVertex a,BezierVertex b,double[] c)
        {
            if(a.SeamReverse)(b.X,b.Y,b.InX,b.InY,a.OutX,a.OutY,a.X,a.Y)=(c[0],c[1],c[2],c[3],c[4],c[5],c[6],c[7]);
            else (a.X,a.Y,a.OutX,a.OutY,b.InX,b.InY,b.X,b.Y)=(c[0],c[1],c[2],c[3],c[4],c[5],c[6],c[7]);
        }
        var fixedNodes=layer.Where(r=>r.IsAlpha).SelectMany(r=>r.Contours).SelectMany(c=>c.Vertices)
            .Where(v=>v.JunctionId!=null).GroupBy(v=>v.JunctionId!).ToDictionary(g=>g.Key,g=>g.First());
        foreach(var v in active.Contours.SelectMany(c=>c.Vertices))
            if(v.JunctionId is {} id && fixedNodes.TryGetValue(id,out var target))
            {var dx=target.X-v.X;var dy=target.Y-v.Y;v.X=target.X;v.Y=target.Y;v.InX+=dx;v.InY+=dy;v.OutX+=dx;v.OutY+=dy;}
        var seams=Edges(active).Where(e=>e.A.SeamId!=null).ToDictionary(e=>e.A.SeamId!,e=>Curve(e.A,e.B));
        // The cleaned silhouette stays authoritative and read-only.
        foreach(var r in layer.Where(r=>r.IsAlpha))foreach(var e in Edges(r))
            if(e.A.SeamId is {} id && seams.ContainsKey(id))seams[id]=Curve(e.A,e.B);
        var nodes=active.Contours.SelectMany(c=>c.Vertices).Where(v=>v.JunctionId!=null)
            .GroupBy(v=>v.JunctionId!).ToDictionary(g=>g.Key,g=>(g.First().X,g.First().Y));
        foreach(var r in layer.Where(r=>!r.IsAlpha))
        {
            bool changed=false;
            foreach(var v in r.Contours.SelectMany(c=>c.Vertices))
                if(v.JunctionId is {} id && nodes.TryGetValue(id,out var point) && (v.X!=point.X || v.Y!=point.Y))
                {var dx=point.X-v.X;var dy=point.Y-v.Y;v.X=point.X;v.Y=point.Y;v.InX+=dx;v.InY+=dy;v.OutX+=dx;v.OutY+=dy;changed=true;}
            foreach(var e in Edges(r))if(e.A.SeamId is {} id && seams.TryGetValue(id,out var c))
                if(!Curve(e.A,e.B).SequenceEqual(c)){Apply(e.A,e.B,c);changed=true;}
            if(changed){r.Edited=true;r.CollapseEvidenceOwnership=false;r.HistoryRevision++;r.TransferredSpans.Clear();}
        }
    }
}
