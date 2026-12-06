using System.Windows;
using System.Windows.Media;

namespace Cuttr.App.Controls;

public enum RegionEditDomain { Vertices, Curves, Regions, Loops, Elements }

public sealed partial class ImageCanvas
{
    private BezierVertex? selectedCurve;
    private BezierContour? selectedLoop;
    private readonly HashSet<BezierVertex> selectedVertices=[];
    private readonly HashSet<BezierVertex> selectedCurves=[];
    public BezierContour? SelectedLoop => selectedLoop;
    public RegionEditDomain EditDomain { get; private set; } = RegionEditDomain.Vertices;
    public BezierVertex? SelectedVertex => selectedVertex;
    public BezierVertex? SelectedCurve => selectedCurve;
    public IReadOnlyCollection<BezierVertex> SelectedVertices => selectedVertices;
    public IReadOnlyCollection<BezierVertex> SelectedCurves => selectedCurves;
    public BezierVertex? CurveEnd => CurveEndFor(selectedCurve);
    public event Action? ElementSelected;
    public event Action<string>? RegionDeleteRequested;
    internal Func<IEnumerable<BezierRegion>> WorkspaceOutlines { get; set; } = () => [];
    internal event Action<string>? LinkedOutlineEdited;

    private BezierVertex? CurveEndFor(BezierVertex? start)=>activeRegion?.Region.Contours.Where(c=>c.Vertices.Contains(start!))
        .Select(c=>c.Vertices[(c.Vertices.IndexOf(start!)+1)%c.Vertices.Count]).FirstOrDefault();

    private void ResetElementSelection(bool notify=false)
    {
        selectedVertex=null;selectedCurve=null;selectedLoop=null;selectedVertices.Clear();selectedCurves.Clear();selectedBoundaries.Clear();
        InvalidateVisual();if(notify)ElementSelected?.Invoke();
    }

    public void ClearElementSelection()=>ResetElementSelection(true);

    public void SetEditDomain(RegionEditDomain domain)
    {
        if (vertexGesture != null) CancelVertexDrag();
        else FinishRegionDrag();
        ReleaseMouseCapture();EditDomain=domain;ResetElementSelection(true);
    }

    public void SelectLoop(BezierContour loop)
    {if(activeRegion?.Region.Contours.Contains(loop)!=true)return;ResetElementSelection();selectedLoop=loop;InvalidateVisual();ElementSelected?.Invoke();}

    private static StreamGeometry LoopGeometry(BezierContour loop)
    {
        var geometry=new StreamGeometry();using(var c=geometry.Open())
        {
            var vertices=loop.Vertices;if(vertices.Count<2)return geometry;
            c.BeginFigure(Anchor(vertices[0]),true,true);
            for(int i=0;i<vertices.Count;i++)
            {var a=vertices[i];var b=vertices[(i+1)%vertices.Count];c.BezierTo(new(a.OutX,a.OutY),new(b.InX,b.InY),Anchor(b),true,false);}
        }
        return geometry;
    }

    public bool DeleteSelectedLoop()
    {
        if(!regionEditable || activeRegion is not {Region.IsEditable:true} item || selectedLoop is not {} loop || !item.Region.Contours.Contains(loop))return false;
        var geometry=LoopGeometry(loop);
        var removed=item.Region.Contours.Where(c=>c==loop || geometry.FillContainsWithDetail(LoopGeometry(c))==IntersectionDetail.FullyContains).ToList();
        if(item.Region.IsLayerOutline && removed.Any(contour=>contour.Vertices.Any(vertex=>vertex.SeamId!=null || vertex.JunctionId!=null)))return false;
        if(removed.Count==item.Region.Contours.Count)
        {
            if(item.Region.IsLayerOutline)return false;
            RegionDeleteRequested?.Invoke(item.Region.Id);return true;
        }
        foreach(var contour in removed)item.Region.Contours.Remove(contour);
        ResetElementSelection();CommitGeometryChange();return true;
    }

    public void SelectElement(BezierVertex vertex,bool additive=false,bool toggle=false)
    {
        if(activeRegion?.Region.Contours.Any(c=>c.Vertices.Contains(vertex))!=true)return;
        selectedLoop=null;
        var selection=EditDomain==RegionEditDomain.Curves?selectedCurves:selectedVertices;
        if(!additive)selection.Clear();
        if(toggle && selection.Contains(vertex))selection.Remove(vertex);else selection.Add(vertex);
        if(EditDomain==RegionEditDomain.Curves)
        {selectedCurves.IntersectWith(activeRegion.Region.Contours.SelectMany(c=>c.Vertices));selectedCurve=selection.Contains(vertex)?vertex:selection.LastOrDefault();selectedVertex=null;selectedVertices.Clear();}
        else
        {selectedVertices.IntersectWith(activeRegion.Region.Contours.SelectMany(c=>c.Vertices));selectedVertex=selection.Contains(vertex)?vertex:selection.LastOrDefault();selectedCurve=null;selectedCurves.Clear();}
        InvalidateVisual();ElementSelected?.Invoke();
    }

    public void SelectElements(IEnumerable<BezierVertex> vertices,bool notify=true)
    {
        if(activeRegion==null || EditDomain==RegionEditDomain.Regions)return;
        var available=activeRegion.Region.Contours.SelectMany(c=>c.Vertices).ToHashSet();
        var values=vertices.Where(available.Contains).Distinct().ToList();selectedLoop=null;
        if(EditDomain==RegionEditDomain.Curves)
        {selectedCurves.Clear();selectedCurves.UnionWith(values);selectedCurve=values.LastOrDefault();selectedVertex=null;selectedVertices.Clear();}
        else
        {selectedVertices.Clear();selectedVertices.UnionWith(values);selectedVertex=values.LastOrDefault();selectedCurve=null;selectedCurves.Clear();}
        InvalidateVisual();if(notify)ElementSelected?.Invoke();
    }

    public void SelectAllElements()
    {
        if(activeRegion?.Region.IsEditable!=true || EditDomain==RegionEditDomain.Regions)return;
        if (PickingContours)
        {
            selectedBoundaries.UnionWith(Targets(activeRegion.Region)
                .Where(t => EditDomain==RegionEditDomain.Loops || t.Surface!=null).Select(t=>t.Contour));
            InvalidateVisual();ElementSelected?.Invoke();return;
        }
        SelectElements(activeRegion.Region.Contours.SelectMany(c=>c.Vertices));
    }

    public void CommitGeometryChange()
    {
        if(activeRegion is not {Region.IsEditable:true} item || !regionEditable)return;
        item.Region.Edited=true;item.Region.TransferredSpans.Clear();InvalidateRegionGeometry(item.Region.Id);
        RegionEdited?.Invoke();InvalidateVisual();ElementSelected?.Invoke();
    }

    private Dictionary<BezierContour,HashSet<BezierVertex>> SelectedRemovalTargets()
    {
        var result=new Dictionary<BezierContour,HashSet<BezierVertex>>();
        if(activeRegion==null)return result;
        var selected=WeldMembers(selectedVertices);
        foreach(var contour in activeRegion.Region.Contours)
        {
            var remove=new HashSet<BezierVertex>();
            if(EditDomain==RegionEditDomain.Vertices)remove.UnionWith(contour.Vertices.Where(selected.Contains));
            else if(EditDomain==RegionEditDomain.Curves)
                foreach(var start in contour.Vertices.Where(selectedCurves.Contains))
                    remove.Add(contour.Vertices[(contour.Vertices.IndexOf(start)+1)%contour.Vertices.Count]);
            if(remove.Count>0)result[contour]=remove;
        }
        return result;
    }

    public bool CanDeleteRegionSelection
    {
        get
        {
            if(!regionEditable || activeRegion is not {Region.IsEditable:true} item)return false;
            if(PickingContours)return selectedBoundaries.Count>0;
            if(EditDomain==RegionEditDomain.Regions)return !item.Region.IsLayerOutline;
            var targets=SelectedRemovalTargets();
            return item.Region.IsLayerOutline || drawingRegion!=null ? targets.Count>0 : CanRemoveTargets(targets);
        }
    }

    private static bool CanRemoveTargets(Dictionary<BezierContour,HashSet<BezierVertex>> targets)
    {
        return targets.Count > 0 && targets.All(pair =>
        {
            var vertices = pair.Key.Vertices;
            return vertices.Count - pair.Value.Count >= 3 && !vertices.Where((v,i) =>
                v.SeamId != null && pair.Value.Contains(vertices[(i+1)%vertices.Count]) ||
                pair.Value.Contains(v) && (v.SeamId != null || v.JunctionId != null)).Any();
        });
    }

    public bool DeleteRegionSelection()
    {
        if(!regionEditable || activeRegion is not {Region.IsEditable:true} item)return false;
        if(PickingContours)return DeletePickedContours(item.Region);
        if(EditDomain==RegionEditDomain.Regions)
        {
            if(item.Region.IsLayerOutline)return DeleteSelectedLoop();
            RegionDeleteRequested?.Invoke(item.Region.Id);return true;
        }
        var targets=SelectedRemovalTargets();
        if(targets.Count==0)return false;
        var removedPoints=targets.Values.SelectMany(group=>group).ToArray();
        FillEditPoint=new(item.Bounds.X+removedPoints.Average(v=>v.X),item.Bounds.Y+removedPoints.Average(v=>v.Y));
        if(drawingRegion!=null)
        {
            foreach(var (loop,removed) in targets)loop.Vertices.RemoveAll(removed.Contains);
            ResetElementSelection(true);return true;
        }
        BeginCutPreview();
        bool workspace=item.Region.IsLayerOutline;
        if(!workspace && !CanRemoveTargets(targets))return false;
        var owners=new Dictionary<BezierContour,BezierRegion>();
        foreach(var loop in targets.Keys)owners[loop]=item.Region;
        var peers=workspace && !item.Region.IsFillerOutline && !item.Region.IsReconstructionShape ? WorkspaceOutlines().ToArray() : [];
        var nodes=targets.Values.SelectMany(v=>v).Where(v=>v.JunctionId!=null).Select(v=>v.JunctionId!).ToHashSet();
        if(nodes.Count>0)
            foreach(var peer in peers)
            foreach(var loop in peer.Contours)
            {
                var matching=loop.Vertices.Where(v=>v.JunctionId!=null && nodes.Contains(v.JunctionId)).ToList();
                if(matching.Count==0)continue;
                if(!targets.TryGetValue(loop,out var removed))targets[loop]=removed=[];
                removed.UnionWith(matching);owners[loop]=peer;
            }
        PrepareDivideDeletion(item.Region,targets,owners);
        var detached=new HashSet<string>();
        var replacements=new Dictionary<string,List<(BezierVertex Start,BezierVertex End,BezierRegion Owner,bool Divide)>>();
        foreach(var (contour,remove) in targets)
        {
            var original=contour.Vertices.ToList();
            var remaining=original.Where(vertex=>!remove.Contains(vertex)).ToList();
            if(remaining.Count<2)
            {
                foreach(var v in original)if(v.SeamId!=null)detached.Add(v.SeamId);
                owners[contour].Contours.Remove(contour);
                continue;
            }
            foreach(var before in remaining)
            {
                int index=original.IndexOf(before),next=(index+1)%original.Count;bool crossed=false;
                var span=new List<BezierVertex>{before};
                while(remove.Contains(original[next])){crossed=true;span.Add(original[next]);next=(next+1)%original.Count;}
                if(!crossed)continue;
                var after=original[next];
                foreach(var v in span)if(v.SeamId!=null)detached.Add(v.SeamId);
                if(before.JunctionId!=null && after.JunctionId!=null && span.Any(v=>v.SeamId!=null))
                {
                    // Opposite incidences agree on the bookends and the removed
                    // junctions, including when extra free anchors were selected.
                    var ends=new[]{before.JunctionId,after.JunctionId}.Order(StringComparer.Ordinal);
                    var removedJunctions=span.Skip(1).Select(v=>v.JunctionId).OfType<string>().Order(StringComparer.Ordinal);
                    var key=string.Join("/",ends)+":"+string.Join("/",removedJunctions);
                    if(!replacements.TryGetValue(key,out var group)) replacements[key]=group=[];
                    group.Add((before,after,owners[contour],span.Where(v=>v.SeamId!=null)
                        .All(v=>v.SeamId!.StartsWith("divide-",StringComparison.Ordinal))));
                }
                before.SeamId=null;before.SeamReverse=false;
                StraightEdge(before,after);
                before.EdgeKind="cut";
            }
            contour.Vertices.Clear();contour.Vertices.AddRange(remaining);
        }
        foreach (var group in replacements.Values)
        {
            if (group.Count<2 || group.Select(p=>p.Owner).Distinct().Count()!=group.Count) continue;
            string seam=(group.All(p=>p.Divide)?"divide-":"")+Guid.NewGuid().ToString("N");
            foreach (var (a,b,_,_) in group)
            {
                a.SeamId=seam;
                a.SeamReverse=string.CompareOrdinal(a.JunctionId,b.JunctionId)>0;
            }
        }
        var changed=owners.Values.ToHashSet();
        foreach(var peer in peers)
        foreach(var v in peer.Contours.SelectMany(c=>c.Vertices))
            if(v.SeamId!=null && detached.Contains(v.SeamId))
            {v.SeamId=null;v.SeamReverse=false;changed.Add(peer);}
        foreach(var peer in changed.Where(r=>r!=item.Region))
        {
            peer.Edited=true;peer.TransferredSpans.Clear();peer.HistoryRevision++;
            InvalidateRegionGeometry(peer.Id,false);
            LinkedOutlineEdited?.Invoke(peer.LayerId);
        }
        ResetElementSelection();CommitGeometryChange();return true;
    }

    public bool SplitSelectedCurves()
    {
        if(activeRegion?.Region.Contours.SelectMany(c=>c.Vertices).Any(v=>v.SeamId!=null)==true)return false;
        if(!regionEditable || activeRegion is not {Region.IsEditable:true} item || EditDomain!=RegionEditDomain.Curves || selectedCurves.Count==0)return false;
        static Point Mix(Point a,Point b,double t)=>a+(b-a)*t;
        var nextSelection=new List<BezierVertex>();bool anyChanged=false;
        foreach(var contour in item.Region.Contours)
        {
            var original=contour.Vertices.ToList();var rebuilt=new List<BezierVertex>();bool contourChanged=false;
            for(int i=0;i<original.Count;i++)
            {
                var a=original[i];var b=original[(i+1)%original.Count];rebuilt.Add(a);
                if(!selectedCurves.Contains(a))continue;
                var p=Mix(Anchor(a),new(a.OutX,a.OutY),.5);var q=Mix(new(a.OutX,a.OutY),new(b.InX,b.InY),.5);var r=Mix(new(b.InX,b.InY),Anchor(b),.5);
                var s=Mix(p,q,.5);var t=Mix(q,r,.5);var middle=Mix(s,t,.5);
                a.OutX=p.X;a.OutY=p.Y;b.InX=r.X;b.InY=r.Y;
                var inserted=new BezierVertex{X=middle.X,Y=middle.Y,InX=s.X,InY=s.Y,OutX=t.X,OutY=t.Y,EdgeKind=a.EdgeKind};
                rebuilt.Add(inserted);nextSelection.Add(a);nextSelection.Add(inserted);contourChanged=anyChanged=true;
            }
            if(contourChanged){contour.Vertices.Clear();contour.Vertices.AddRange(rebuilt);}
        }
        if(!anyChanged)return false;
        selectedCurves.Clear();selectedCurves.UnionWith(nextSelection);selectedCurve=nextSelection.LastOrDefault();
        CommitGeometryChange();return true;
    }

    private BezierVertex? FindCurve(RegionItem item,Point point)
    {
        return NearestEdge(item,point,7,false) is {} hit ? hit.Contour.Vertices[hit.Edge] : null;
    }

    private void DrawSelectedCurve(DrawingContext dc,RegionItem item)
    {
        if(item==activeRegion)DrawContourSelection(dc,item.Region);
        if(item==activeRegion && EditDomain==RegionEditDomain.Regions && selectedLoop is {} loop && item.Region.Contours.Contains(loop))
            dc.DrawGeometry(null,new Pen(Brush("PromptBrush"),3/Zoom),LoopGeometry(loop));
        if(item!=activeRegion || EditDomain!=RegionEditDomain.Curves)return;
        foreach(var a in selectedCurves)
        {
            var b=CurveEndFor(a);if(b==null)continue;
            var geometry=new StreamGeometry();using(var c=geometry.Open())
            {c.BeginFigure(Anchor(a),false,false);c.BezierTo(new(a.OutX,a.OutY),new(b.InX,b.InY),Anchor(b),true,false);}
            dc.DrawGeometry(null,new Pen(Brush("PromptBrush"),3/Zoom),geometry);
        }
        if(selectedCurve is not {} selected || CurveEndFor(selected) is not {} end)return;
        if(item.Region.IsLayerOutline)
        {
            DrawLayerTangent(dc,Anchor(selected),new(selected.OutX,selected.OutY));
            DrawLayerTangent(dc,Anchor(end),new(end.InX,end.InY));
            DrawLayerAnchor(dc,Anchor(selected),true);
            DrawLayerAnchor(dc,Anchor(end),false);
            return;
        }
        var pen=new Pen(Brush("MutedBrush"),1/Zoom);
        dc.DrawLine(pen,Anchor(selected),new(selected.OutX,selected.OutY));dc.DrawLine(pen,Anchor(end),new(end.InX,end.InY));
        foreach(var p in new[]{new Point(selected.OutX,selected.OutY),new Point(end.InX,end.InY)})
            dc.DrawEllipse(Brush("PromptBrush"),pen,p,4/Zoom,4/Zoom);
    }
}
