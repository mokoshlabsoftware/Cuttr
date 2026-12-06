using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    private sealed record VertexGesture(MouseButton Button, Point Start, ModifierKeys Modifiers,
        BezierVertex? Vertex, string Handle)
    {
        public bool Moved { get; set; }
        public bool BoxSelect => Button == MouseButton.Left &&
            (Vertex == null || (Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0);
    }

    private VertexGesture? vertexGesture;
    private Rect? vertexSelectionBox;

    private IEnumerable<RegionItem> VertexTargets()
    {
        if (activeRegion is {} active && ShowsRegionAnchors(active)) yield return active;
        foreach (var item in regions.AsEnumerable().Reverse())
            if (item != activeRegion && item.CanActivateOutline && ShowsRegionAnchors(item)) yield return item;
    }

    private void ActivateVertexTarget(RegionItem item)
    {
        if (item == activeRegion) return;
        activeRegion = item;
        ResetElementSelection();
        RegionSelected?.Invoke(item.Region.Id);
        Focus();
    }

    internal bool StartVertexGesture(Point point, MouseButton button, int clickCount, ModifierKeys modifiers)
    {
        if (button is not (MouseButton.Left or MouseButton.Right) || !regionEditable || EditDomain!=RegionEditDomain.Vertices)
            return false;
        bool insert = button==MouseButton.Left && clickCount==2 && modifiers==ModifierKeys.None;
        bool InsertAtVisibleLine()
        {
            if (activeRegion is {Lines:true,Region.IsEditable:true} active && InsertVertex(active,point)) return true;
            return regions.AsEnumerable().Reverse().Any(owner=>owner!=activeRegion && owner.CanActivateOutline &&
                owner.Lines && owner.Region.IsEditable && InsertVertex(owner,point));
        }
        if (!showRegionPoints || !VertexTargets().Any()) return insert && InsertAtVisibleLine();

        var hit = (from owner in VertexTargets()
                   from vertex in owner == activeRegion && selectedVertex != null
                       ? PickableAnchors(owner.Region).Prepend(selectedVertex) : PickableAnchors(owner.Region)
                   let distance = (point - ViewPoint(owner, vertex.X, vertex.Y)).LengthSquared
                   where distance <= 100
                   orderby distance
                   select (Owner: owner, Vertex: vertex, Distance: distance)).FirstOrDefault();
        var target = hit.Vertex;
        var targetOwner = hit.Owner;
        string handle = "anchor";
        if (activeRegion is {} item && selectedVertex is {} selected && (button == MouseButton.Right ||
            (modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) == 0))
        {
            var origin = ViewPoint(item, selected.X, selected.Y);
            foreach (var (name, x, y) in new[] { ("in", selected.InX, selected.InY), ("out", selected.OutX, selected.OutY) })
            {
                var location = ViewPoint(item, x, y);
                if ((location - origin).Length <= 5 || (point - location).Length >= 7 ||
                    (hit.Vertex != null && (hit.Distance <= 25 || (point - location).LengthSquared >= hit.Distance)))
                    continue;
                target = selected;
                targetOwner = item;
                handle = name;
                break;
            }
        }

        if(button==MouseButton.Right && selectedVertices.Count>1 && activeRegion is {} current &&
            (targetOwner!=current || target!=null && !selectedVertices.Contains(target)))
        {target=null;targetOwner=null;handle="anchor";}
        if (targetOwner != null) ActivateVertexTarget(targetOwner);
        if (target==null && insert && InsertAtVisibleLine()) return true;
        vertexGesture = new(button, point, modifiers, target, handle);
        CaptureMouse();
        return true;
    }

    internal bool UpdateVertexGesture(Point point)
    {
        if (vertexGesture is not {} gesture) return false;
        if (!gesture.Moved)
        {
            var delta = point - gesture.Start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return true;
            gesture.Moved = true;
            if (!gesture.BoxSelect && gesture.Vertex is {} vertex)
                BeginDrag(vertex, gesture.Handle, preserveSelection: selectedVertices.Contains(vertex));
        }

        if (gesture.BoxSelect)
        {
            vertexSelectionBox = new Rect(gesture.Start, point);
            InvalidateVisual();
        }
        else if (gesture.Vertex != null && activeRegion is {} item)
        {
            var delta = LocalPoint(item, point) - LocalPoint(item, gesture.Start);
            var origin = gesture.Handle switch
            {
                "in" => new Point(dragOriginal.InX, dragOriginal.InY),
                "out" => new Point(dragOriginal.OutX, dragOriginal.OutY),
                _ => new Point(dragOriginal.X, dragOriginal.Y)
            };
            MoveRegionPoint(origin + delta);
        }
        return true;
    }

    internal bool EndVertexGesture(Point point, MouseButton button)
    {
        if (vertexGesture is not {} gesture) return false;
        if (gesture.Button != button) return true;
        UpdateVertexGesture(point);
        var selectionBox = vertexSelectionBox;
        ClearVertexGesture();
        FinishRegionDrag();
        ReleaseMouseCapture();

        if (gesture.Button == MouseButton.Right)
        {
            if (!gesture.Moved)
            {
                if (gesture.Vertex is {} vertex && !selectedVertices.Contains(vertex))
                    SelectElement(vertex);
                OpenVertexMenu(point, gesture.Vertex == null);
            }
        }
        else
        {
            bool toggle = gesture.Modifiers.HasFlag(ModifierKeys.Control);
            bool additive = toggle || gesture.Modifiers.HasFlag(ModifierKeys.Shift);
            if (selectionBox is {} box)
            {
                var match = VertexTargets().Select(owner => (Owner: owner, Hits: owner.Region.Contours.SelectMany(c=>c.Vertices)
                    .Where(v => box.Contains(ViewPoint(owner, v.X, v.Y))).ToList()))
                    .FirstOrDefault(candidate => candidate.Hits.Count > 0);
                if (match.Owner != null) ActivateVertexTarget(match.Owner);
                var hits = match.Hits ?? [];
                var selection = additive ? new HashSet<BezierVertex>(selectedVertices) : [];
                if (toggle) selection.SymmetricExceptWith(hits);
                else selection.UnionWith(hits);
                SelectElements(selection);
            }
            else if (gesture.Vertex is {} vertex)
            {
                if (!gesture.Moved && (additive || !selectedVertices.Contains(vertex)))
                    SelectElement(vertex, additive, toggle);
            }
            else if (!additive && (busy || !SelectRegionAt(point))) ClearElementSelection();
        }
        return true;
    }

    private void ClearVertexGesture()
    {
        vertexGesture = null;
        vertexSelectionBox = null;
        InvalidateVisual();
    }

    private void OpenVertexMenu(Point point, bool onBackground)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        if (onBackground && activeRegion is {} active && FindCurve(active,point) != null)
        {
            var insert = L.With(new MenuItem(), "Header", L.Get("VxInst"));
            insert.Click += (_, _) =>
            {
                if (activeRegion is {} current && current.Region.Id == active.Region.Id)
                    InsertVertex(current,point);
            };
            menu.Items.Add(insert);
        }
        var delete = L.With(new MenuItem { IsEnabled = CanDeleteRegionSelection, InputGestureText = "Delete" },
            "Header", L.Get("RCur06"));
        delete.Click += (_, _) => DeleteRegionSelection();
        menu.Items.Add(delete);
        var merge=L.With(new MenuItem{IsEnabled=CanMergeAnchors(selectedVertices)},"Header",
            L.Get(selectedVertices.Count==2?"AncTwo":"AncMrg"));
        merge.Click+=(_,_)=>MergeAnchors(selectedVertices);
        menu.Items.Add(merge);
        var area=L.With(new MenuItem{IsEnabled=activeRegion?.Region.IsEditable==true && regionEditable},"Header",L.Get("AncAre"));
        area.Click+=(_,_)=>OpenMergeArea(point);
        menu.Items.Add(area);
        var selectAll = L.With(new MenuItem(), "Header", L.Get("RCSa02"));
        selectAll.Click += (_, _) => SelectAllElements();
        menu.Items.Add(selectAll);
        menu.IsOpen = true;
    }

    private void DrawVertexSelectionBox(DrawingContext dc)
    {
        if (vertexSelectionBox is not {} box) return;
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)), new Pen(Brushes.Black, 3), box);
        dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, box);
    }
}
