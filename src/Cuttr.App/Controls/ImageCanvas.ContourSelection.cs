using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    private sealed class ContourTarget(BezierContour contour)
    {
        public readonly BezierContour Contour = contour;
        public readonly StreamGeometry Boundary = LoopGeometry(contour);
        public double Area;
        public ContourTarget? Parent;
        public int Depth;
        public GeometryGroup? Surface;
    }

    private readonly HashSet<BezierContour> selectedBoundaries = [];
    private BezierRegion? topologyOwner;
    private long topologyRevision;
    private List<ContourTarget> contourTargets = [];
    internal bool PickingContours => EditDomain is RegionEditDomain.Loops or RegionEditDomain.Elements;
    internal HashSet<string> SelectedContourIds() => selectedBoundaries.Select(c=>c.Vertices[0].Id).ToHashSet();
    internal void RestoreContourSelection(HashSet<string> ids)
    {
        if (!PickingContours || activeRegion == null || ids.Count == 0) return;
        selectedBoundaries.UnionWith(activeRegion.Region.Contours.Where(c=>c.Vertices.Count>0 && ids.Contains(c.Vertices[0].Id)));
        InvalidateVisual();
        ElementSelected?.Invoke();
    }

    private List<ContourTarget> Targets(BezierRegion region)
    {
        if (topologyOwner == region && topologyRevision == region.HistoryRevision) return contourTargets;
        var targets = region.Contours.Where(c => c.Vertices.Count >= 2).Select(c => new ContourTarget(c)).ToList();
        foreach (var target in targets) target.Area = target.Boundary.GetArea();
        targets.Sort((a,b) => b.Area.CompareTo(a.Area));
        for (int i = 0; i < targets.Count; i++)
        {
            var child = targets[i];
            for (int j = i-1; j >= 0; j--)
            {
                var parent = targets[j];
                if (parent.Contour.FillGroup != child.Contour.FillGroup ||
                    !parent.Boundary.Bounds.Contains(child.Boundary.Bounds) ||
                    parent.Boundary.FillContainsWithDetail(child.Boundary) != IntersectionDetail.FullyContains) continue;
                child.Parent = parent;
                child.Depth = parent.Depth + 1;
                break;
            }
        }
        foreach (var target in targets.Where(t => t.Depth % 2 == 0))
        {
            var surface = new GeometryGroup { FillRule = FillRule.EvenOdd };
            surface.Children.Add(target.Boundary);
            foreach (var hole in targets.Where(t => t.Parent == target)) surface.Children.Add(hole.Boundary);
            surface.Freeze();
            target.Surface = surface;
        }
        topologyOwner = region;
        topologyRevision = region.HistoryRevision;
        return contourTargets = targets;
    }

    internal void PickContour(Point local, bool additive = false, bool toggle = false, bool keepSelected = false)
    {
        if (activeRegion == null || !PickingContours) return;
        var targets = Targets(activeRegion.Region);
        ContourTarget? hit = null;
        if (EditDomain == RegionEditDomain.Elements)
            hit = targets.LastOrDefault(t => t.Surface?.FillContains(local) == true);
        else
        {
            // At a narrow gap both edges can be within the click tolerance.
            foreach (double width in new[] { 2d, 5d, 8d, 12d })
            {
                var pen = new Pen(Brushes.Black,width/Zoom);
                hit = targets.LastOrDefault(t => t.Boundary.StrokeContains(pen,local));
                if (hit != null) break;
            }
        }
        if (keepSelected && (hit == null || selectedBoundaries.Contains(hit.Contour))) return;
        if (!additive) selectedBoundaries.Clear();
        if (hit != null && !(toggle && selectedBoundaries.Remove(hit.Contour))) selectedBoundaries.Add(hit.Contour);
        InvalidateVisual();
        ElementSelected?.Invoke();
    }

    private bool ContourMouseDown(RegionItem item, Point point, MouseButton button)
    {
        var modifiers = Keyboard.Modifiers;
        bool right = button == MouseButton.Right;
        PickContour(LocalPoint(item, point), !right && (modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0,
            !right && modifiers.HasFlag(ModifierKeys.Control), keepSelected:right);
        if (right)
        {
            var menu = new ContextMenu { PlacementTarget = this };
            var delete = new MenuItem { Header = L.Get(EditDomain == RegionEditDomain.Loops ? "SelDlL" : "SelDlE"),
                IsEnabled = CanDeleteRegionSelection, InputGestureText = "Delete" };
            delete.Click += (_,_) => DeleteRegionSelection();
            menu.Items.Add(delete);
            menu.IsOpen = true;
        }
        return true;
    }

    private void DrawContourSelection(DrawingContext dc, BezierRegion region)
    {
        if (!PickingContours || selectedBoundaries.Count == 0) return;
        var ink = Brush("PromptBrush");
        foreach (var target in Targets(region).Where(t => selectedBoundaries.Contains(t.Contour)))
        {
            System.Windows.Media.Geometry? geometry = EditDomain == RegionEditDomain.Elements ? target.Surface : target.Boundary;
            if (geometry == null) continue;
            if (EditDomain == RegionEditDomain.Elements)
            {
                dc.PushOpacity(.35);
                dc.DrawGeometry(ink, null, geometry);
                dc.Pop();
            }
            dc.DrawGeometry(null, new Pen(Brushes.Black, 4/Zoom), geometry);
            dc.DrawGeometry(null, new Pen(ink, 2/Zoom), geometry);
        }
    }

    private bool DeletePickedContours(BezierRegion region)
    {
        var removed = Targets(region).Where(t => selectedBoundaries.Contains(t.Contour) ||
            EditDomain == RegionEditDomain.Elements && t.Parent != null && selectedBoundaries.Contains(t.Parent.Contour))
            .Select(t => t.Contour).ToHashSet();
        if (removed.Count == 0) return false;
        BeginCutPreview();
        region.Contours.RemoveAll(removed.Contains);
        if (!region.IsFillerOutline && !region.IsReconstructionShape)
            DetachRemovedLinks(removed);
        ResetElementSelection();
        CommitGeometryChange();
        return true;
    }

    private void DetachRemovedLinks(HashSet<BezierContour> removed)
    {
        var anchors = removed.SelectMany(c=>c.Vertices).ToArray();
        var seams = anchors.Select(v=>v.SeamId).OfType<string>().ToHashSet();
        var junctions = anchors.Select(v=>v.JunctionId).OfType<string>().ToHashSet();
        if (seams.Count==0 && junctions.Count==0) return;
        var outlines = WorkspaceOutlines().ToArray();
        var remaining = outlines.SelectMany(r=>r.Contours.SelectMany(c=>c.Vertices).Select(v=>(r,v))).ToList();
        junctions.ExceptWith(remaining.Where(p=>p.v.JunctionId!=null).GroupBy(p=>p.v.JunctionId!)
            .Where(g=>g.Select(p=>p.r.LayerId).Distinct().Count()>1).Select(g=>g.Key));
        foreach (var group in remaining.GroupBy(p=>p.r))
        {
            bool changed=false;
            foreach (var (_,v) in group)
            {
                if (v.SeamId!=null && seams.Contains(v.SeamId)) {v.SeamId=null;v.SeamReverse=false;changed=true;}
                if (v.JunctionId!=null && junctions.Contains(v.JunctionId)) {v.JunctionId=null;changed=true;}
            }
            if (!changed || group.Key==activeRegion?.Region) continue;
            group.Key.HistoryRevision++;
            LinkedOutlineEdited?.Invoke(group.Key.LayerId);
        }
    }
}
