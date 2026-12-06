namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    // At the end of a shared cut the two outside edges have different neighbors.
    // Dissolving that junction independently in both rings opens a wedge. Extend
    // the shared run to the active ring's surviving neighbor before dissolving it.
    private static void PrepareDivideDeletion(BezierRegion active,
        Dictionary<BezierContour, HashSet<BezierVertex>> targets,
        Dictionary<BezierContour, BezierRegion> owners)
    {
        static BezierVertex Neighbor(BezierContour loop, BezierVertex v, int direction)
            => loop.Vertices[(loop.Vertices.IndexOf(v)+direction+loop.Vertices.Count)%loop.Vertices.Count];

        static void Link(BezierVertex a, BezierVertex b)
        {
            if (a.SeamId!=null || b.SeamId!=null) return;
            a.SeamId=b.SeamId="divide-"+Guid.NewGuid().ToString("N");
            a.SeamReverse=false;
            b.SeamReverse=true;
        }

        var paired=targets.Where(pair=>owners[pair.Key]!=active)
            .SelectMany(pair=>pair.Value.Where(v=>v.JunctionId!=null).Select(v=>(Loop:pair.Key,Anchor:v)))
            .ToLookup(p=>p.Anchor.JunctionId!);
        foreach (var loop in active.Contours.Where(targets.ContainsKey))
        foreach (var v in targets[loop])
        {
            if (v.JunctionId?.StartsWith("contact-",StringComparison.Ordinal)!=true) continue;
            foreach (var (peerLoop,peer) in paired[v.JunctionId])
            {
                var previous=Neighbor(loop,v,-1);
                var next=Neighbor(loop,v,1);
                var peerPrevious=Neighbor(peerLoop,peer,-1);
                var peerNext=Neighbor(peerLoop,peer,1);
                bool incoming=previous.JunctionId!=null && previous.JunctionId==peerNext.JunctionId;
                bool outgoing=next.JunctionId!=null && next.JunctionId==peerPrevious.JunctionId;
                // Older files stored the contact IDs without identifying the cubic.
                if (incoming) Link(previous,peer);
                if (outgoing) Link(v,peerPrevious);
                if (incoming==outgoing) continue;

                // A span already linked to another owner cannot be used as the new
                // exterior bridge. Likewise a disappearing ring has no replacement edge.
                if ((incoming ? v : previous).SeamId!=null || (incoming ? peerPrevious : peer).SeamId!=null ||
                    loop.Vertices.Count-targets[loop].Count<2 || peerLoop.Vertices.Count-targets[peerLoop].Count<2)
                    continue;
                var outside=incoming ? next : previous;
                while (targets[loop].Contains(outside) && outside.JunctionId==null)
                    outside=Neighbor(loop,outside,incoming ? 1 : -1);
                if (targets[loop].Contains(outside)) continue;
                // Document-space translation between the two cropped rings is
                // available even if the peer is hidden or outside the viewport.
                double x=peer.X+(outside.X-v.X), y=peer.Y+(outside.Y-v.Y);
                outside.JunctionId ??= "contact-"+Guid.NewGuid().ToString("N");
                var inserted=new BezierVertex { X=x,Y=y,InX=x,InY=y,OutX=x,OutY=y,
                    JunctionId=outside.JunctionId, EdgeKind=incoming ? peerPrevious.EdgeKind : "cut" };
                int slot=peerLoop.Vertices.IndexOf(peer)+(incoming ? 0 : 1);
                peerLoop.Vertices.Insert(slot,inserted);
                if (incoming)
                {
                    Link(v,inserted);
                    StraightEdge(peerPrevious,inserted);
                }
                else
                {
                    Link(outside,peer);
                    StraightEdge(inserted,peerNext);
                    inserted.EdgeKind=peer.EdgeKind;
                }
            }
        }
    }

    private static void StraightEdge(BezierVertex a,BezierVertex b)
    {
        double dx=(b.X-a.X)/3,dy=(b.Y-a.Y)/3;
        a.OutX=a.X+dx;a.OutY=a.Y+dy;
        b.InX=b.X-dx;b.InY=b.Y-dy;
    }
}
