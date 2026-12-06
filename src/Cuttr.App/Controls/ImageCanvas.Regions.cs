using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaGeometry = System.Windows.Media.Geometry;

namespace Cuttr.App.Controls;

public record RegionItem(BezierRegion Region, Rect Bounds, string AlphaPath, bool ReferenceOnly = false,
    bool CanActivateOutline = false, bool Lines = true, bool Points = true);

public sealed partial class ImageCanvas
{
    private List<RegionItem> regions=[];
    private readonly Dictionary<string,BitmapImage> regionAlphas=[];
    private readonly Dictionary<string,(int Amount, MediaGeometry Geometry)> regionFills=[];
    private readonly Dictionary<(string Id,string Kind),StreamGeometry> regionLines=[];
    private readonly Dictionary<string,StreamGeometry> layerAnchors=[];
    private readonly Dictionary<string,List<BezierVertex>> pickableAnchors=[];
    private double anchorZoom;
    private Task regionPreparation = Task.CompletedTask;
    private long regionRevision;
    private RegionItem? activeRegion,drawingRegion;
    private BezierVertex? dragVertex,selectedVertex;
    private string dragHandle="";
    private bool regionEditable,showRegionPoints,dragChanged;
    private readonly Dictionary<string,List<BezierContour>> fitPreview=[];
    private readonly record struct VertexPosition(double X, double Y, double InX, double InY, double OutX, double OutY)
    {
        public VertexPosition(BezierVertex vertex) : this(vertex.X, vertex.Y, vertex.InX, vertex.InY, vertex.OutX, vertex.OutY) { }
        public void Apply(BezierVertex vertex, double dx = 0, double dy = 0) =>
            (vertex.X, vertex.Y, vertex.InX, vertex.InY, vertex.OutX, vertex.OutY) =
                (X + dx, Y + dy, InX + dx, InY + dy, OutX + dx, OutY + dy);
    }

    private VertexPosition dragOriginal;
    private (BezierVertex Vertex, VertexPosition Original)[] dragAnchors = [];
    private readonly Dictionary<BezierRegion, (BezierVertex Vertex, VertexPosition Original)[]> dragPeerAnchors = [];
    private readonly List<(BezierRegion Region,BezierVertex Vertex,bool Outgoing,Point Original)> dragPeerHandles = [];
    public event Action? RegionEdited;
    internal event Action<BezierRegion?>? DragGeometryChanged;
    internal Point? FillEditPoint {get;private set;}
    public event Action<BezierRegion>? RegionCreated;
    public event Action<string>? RegionSelected;
    internal event Action<string,string>? SharedEdgeSplit;
    internal IReadOnlyList<RegionItem> DisplayedRegions=>regions;
    internal bool IsEditingRegion => vertexGesture != null || dragVertex != null;
    internal double RegionOpacity(RegionItem item) =>
        item.Region.IsLayerOutline && item != activeRegion && item != drawingRegion ? .30 : 1;
    internal bool ShowsRegionAnchors(RegionItem item) =>
        showRegionPoints && item.Points && item.Region.IsEditable && (!item.ReferenceOnly || item.CanActivateOutline) &&
        (item.Region.IsLayerOutline || (EditDomain==RegionEditDomain.Vertices && item==activeRegion));
    public string? ActiveRegionId=>activeRegion?.Region.Id;
    public void RefreshSharedGeometry()
    {
        regionFills.Clear();regionLines.Clear();layerAnchors.Clear();pickableAnchors.Clear();InvalidateVisual();
    }
    public void ApplyFitPreview(IReadOnlyDictionary<string,List<BezierContour>> patches)
    {
        foreach(var pair in patches)
        {
            fitPreview[pair.Key]=pair.Value;
            regionFills.Remove(pair.Key);
            layerAnchors.Remove(pair.Key);
            pickableAnchors.Remove(pair.Key);
            foreach(var key in regionLines.Keys.Where(k=>k.Id==pair.Key).ToArray())regionLines.Remove(key);
        }
        InvalidateVisual();
    }
    public void ClearFitPreview()
    {
        if(fitPreview.Count==0)return;
        foreach(var id in fitPreview.Keys.ToArray())
        {
            regionFills.Remove(id);
            layerAnchors.Remove(id);layerAnchors.Remove(id+"#active");
            pickableAnchors.Remove(id);
            foreach(var key in regionLines.Keys.Where(k=>k.Id==id).ToArray())regionLines.Remove(key);
        }
        fitPreview.Clear();InvalidateVisual();
    }
    private IReadOnlyList<BezierContour> LiveContours(BezierRegion region)=>
        fitPreview.TryGetValue(region.Id,out var contours)?contours:region.Contours;

    public void SetRegions(IEnumerable<RegionItem> values,bool editable,bool points)
    {
        var id=activeRegion?.Region.Id;
        var next=values.ToList();
        if (regionEditable == editable && showRegionPoints == points && regions.SequenceEqual(next)) return;
        if(edgePreview is {} preview && !next.Any(r=>ReferenceEquals(r.Region,preview.Item.Region))){edgePreview=null;imageDrawing=null;}
        foreach (var previous in regions)
            if (!next.Any(r => ReferenceEquals(r.Region, previous.Region))) InvalidateRegionGeometry(previous.Region.Id, false);
        // A refresh may replace model objects (undo, reload, layer selection).
        // Never keep a handle from the old region attached to the new one.
        var editableItems = next.Where(item=>!item.ReferenceOnly);
        var selected = editableItems.FirstOrDefault(r=>r.Region.Id==id)
            ??editableItems.FirstOrDefault(r=>!r.Region.IsAlpha)
            ??editableItems.FirstOrDefault(r=>r.Region.IsLayerOutline);
        bool regionChanged = !ReferenceEquals(selected?.Region,activeRegion?.Region);
        bool lostAnchorSelection = regionChanged && selectedVertices.Count>0;
        if (regionChanged || vertexGesture != null && (!editable || !points))
        {
            CancelVertexDrag();
            if (regionChanged) ResetElementSelection();
            ReleaseMouseCapture();
        }
        if(drawingRegion!=null && (!editable || !next.Any(r=>r.Region.LayerId==drawingRegion.Region.LayerId)))CancelDrawing();
        regions=next;regionEditable=editable;showRegionPoints=points;
        activeRegion=selected;
        if (lostAnchorSelection) ElementSelected?.Invoke();
        var used=regions.Where(r=>!r.Region.IsAlpha && !r.Region.IsRejected).Select(r=>r.AlphaPath).ToHashSet();
        foreach(var path in regionAlphas.Keys.Where(p=>!used.Contains(p)).ToArray())regionAlphas.Remove(path);
        regionPreparation = PrepareRegionAlphasAsync(used, ++regionRevision);
        _ = ObserveImagesAsync(regionPreparation);
        InvalidateVisual();
    }
    private async Task PrepareRegionAlphasAsync(IEnumerable<string> paths, long revision)
    {
        foreach (var path in paths)
        {
            if (regionAlphas.ContainsKey(path)) continue;
            var bitmap = await ImageAssetCache.GetAsync(path);
            if (revision != regionRevision) return;
            regionAlphas[path] = bitmap;
        }
        if (revision == regionRevision) InvalidateVisual();
    }
    private void InvalidateRegionGeometry(string id, bool edited = true)
    {
        var region = regions.Select(r=>r.Region).Append(drawingRegion?.Region).FirstOrDefault(r=>r?.Id==id);
        if(edgePreview?.Item.Region.Id==id)imageDrawing=null;
        if (region != null && edited) region.HistoryRevision++;
        regionFills.Remove(id);
        layerAnchors.Remove(id);layerAnchors.Remove(id+"#active");
        pickableAnchors.Remove(id);
        foreach (var key in regionLines.Keys.Where(k => k.Id == id).ToArray()) regionLines.Remove(key);
    }

    public void SelectRegion(string id)
    {
        if (vertexGesture != null) { CancelVertexDrag(); ReleaseMouseCapture(); }
        activeRegion=regions.FirstOrDefault(r=>!r.ReferenceOnly && r.Region.Id==id);ResetElementSelection();InvalidateVisual();ElementSelected?.Invoke();
    }

    public bool FitRegion(string id)
    {
        var item=regions.FirstOrDefault(r=>r.Region.Id==id);
        if(item==null)return false;
        var local=FillGeometry(item.Region).Bounds;
        if(local.IsEmpty || local.Width<=0 || local.Height<=0)return false;
        FitSelection(new(item.Bounds.X+local.X,item.Bounds.Y+local.Y,local.Width,local.Height));
        return true;
    }

    public void BeginRegion(RegionItem item)
    {
        CancelDrawing();drawingRegion=item;activeRegion=item;regionEditable=true;showRegionPoints=true;
        Focus();Cursor=Cursors.Cross;InvalidateVisual();
    }

    public void CancelDrawing()
    {CancelVertexDrag();drawingRegion=null;ResetElementSelection(selectedVertices.Count>0);ReleaseMouseCapture();Cursor=Cursors.Hand;InvalidateVisual();}

    private Point ViewPoint(RegionItem item,double x,double y)
    {var p=viewport.DocumentToView(new(item.Bounds.X+x,item.Bounds.Y+y));return new(p.X,p.Y);}
    private Point LocalPoint(RegionItem item,Point view)
    {var p=viewport.ViewToDocument(new(view.X,view.Y));return new(p.X-item.Bounds.X,p.Y-item.Bounds.Y);}
    private static Point Anchor(BezierVertex v)=>new(v.X,v.Y);

    private MediaGeometry FillGeometry(BezierRegion region)
    {
        if(regionFills.TryGetValue(region.Id,out var existing) && existing.Amount==region.PushPull)return existing.Geometry;
        var contours=LiveContours(region);
        StreamGeometry Trace(IEnumerable<BezierContour> loops)
        {
            var path=new StreamGeometry{FillRule=FillRule.EvenOdd};
            using var context=path.Open();
            foreach(var contour in loops)
            {
                var vertices=contour.Vertices;if(vertices.Count<2)continue;
                context.BeginFigure(Anchor(vertices[0]),true,true);
                for(int i=0;i<vertices.Count;i++)
                {var a=vertices[i];var b=vertices[(i+1)%vertices.Count];context.BezierTo(new(a.OutX,a.OutY),new(b.InX,b.InY),Anchor(b),true,false);}
            }
            return path;
        }
        MediaGeometry geometry;
        if(region.PushPull==0)geometry=Trace(contours);
        else
        {
            geometry=MediaGeometry.Empty;
            foreach(var group in contours.GroupBy(c=>c.FillGroup))
                geometry=MediaGeometry.Combine(geometry,Trace(group),GeometryCombineMode.Union,null);
            var stroke=new Pen(Brushes.Black,2*Math.Abs(region.PushPull)) { LineJoin=PenLineJoin.Round };
            geometry=MediaGeometry.Combine(geometry,geometry.GetWidenedPathGeometry(stroke),
                region.PushPull>0?GeometryCombineMode.Union:GeometryCombineMode.Exclude,null);
        }
        geometry.Freeze();regionFills[region.Id]=(region.PushPull,geometry);return geometry;
    }

    private void DrawRegions(DrawingContext dc)
    {
        foreach(var item in regions.OrderBy(item=>item.Region.IsLayerOutline && item==activeRegion)
            .Concat(drawingRegion is {} draft?[draft]:Array.Empty<RegionItem>()))
        {
            var origin=ViewPoint(item,0,0);
            var local=item.Region.IsLayerOutline && item!=drawingRegion?FillGeometry(item.Region).Bounds:Rect.Empty;
            if(local.IsEmpty)local=new(0,0,item.Bounds.Width,item.Bounds.Height);
            if (!new Rect(origin.X+local.X*Zoom, origin.Y+local.Y*Zoom, local.Width*Zoom, local.Height*Zoom)
                .IntersectsWith(new Rect(-8, -8, ActualWidth + 16, ActualHeight + 16))) continue;
            dc.PushTransform(new MatrixTransform(Zoom,0,0,Zoom,origin.X,origin.Y));
            var region=item.Region;
            if(region.IsRejected)
            {
                var warning = Brush("WarningBrush");
                var geometry = FillGeometry(region);
                dc.PushOpacity(.3);
                dc.DrawGeometry(warning, null, geometry);
                dc.Pop();
                dc.DrawGeometry(null, new Pen(warning, 1.5 / Zoom) { DashStyle = DashStyles.Dash }, geometry);
                dc.Pop();
                continue;
            }
            double opacity = RegionOpacity(item);
            if (opacity < 1) dc.PushOpacity(opacity);
            var markers=new HashSet<(int X,int Y)>();
            bool ShowMarker(Point p,bool selected=false)
            {
                var screen=new Point(origin.X+p.X*Zoom,origin.Y+p.Y*Zoom);
                if(screen.X<0 || screen.Y<0 || screen.X>ActualWidth || screen.Y>ActualHeight)return false;
                return markers.Add(((int)(screen.X/8),(int)(screen.Y/8))) || selected;
            }
            if(item!=drawingRegion && item.Lines)
            {
                if(region.IsLayerOutline)
                {
                    var geometry=FillGeometry(region);
                    dc.DrawGeometry(null,new Pen(Brushes.Black,3/Zoom),geometry);
                    var pen=new Pen(Brushes.White,(item==activeRegion?1.5:1)/Zoom);
                    if(region.IsFillerOutline)pen.DashStyle=DashStyles.Dash;
                    dc.DrawGeometry(null,pen,geometry);
                }
                else foreach(var kind in new[]{"alpha","cut","transferred"})
                    dc.DrawGeometry(null,new Pen(Brush(kind=="alpha"?"AccentBrush":"CutEdgeBrush"),(item==activeRegion?1.8:1)/Zoom),BoundaryGeometry(region,kind));
            }
            if(item.Lines && !region.IsAlpha && item!=drawingRegion && regionAlphas.TryGetValue(item.AlphaPath, out var alpha))
            {
                dc.PushOpacityMask(new ImageBrush(alpha){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Viewbox=new(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute,Viewport=new(0,0,item.Bounds.Width,item.Bounds.Height),Stretch=Stretch.Fill});
                dc.PushOpacity(item==activeRegion?.18:.09);
                dc.DrawGeometry(Brush(item==activeRegion?"PromptBrush":"AccentBrush"),null,FillGeometry(region));
                dc.Pop();dc.Pop();
            }
            foreach(var contour in LiveContours(region))
            {
                var vertices=contour.Vertices;
                int edges=item==drawingRegion?vertices.Count-1:vertices.Count;
                if(item==drawingRegion)for(int i=0;i<edges;i++)
                {
                    var a=vertices[i];var b=vertices[(i+1)%vertices.Count];
                    var curve=new StreamGeometry();using(var c=curve.Open())
                    {c.BeginFigure(Anchor(a),false,false);c.BezierTo(new(a.OutX,a.OutY),new(b.InX,b.InY),Anchor(b),true,false);}
                    dc.DrawGeometry(null,new Pen(Brush(a.EdgeKind=="alpha"?"AccentBrush":"CutEdgeBrush"),(item==activeRegion?1.8:1)/Zoom),curve);
                }
                if(!region.IsLayerOutline && ShowsRegionAnchors(item))for(int index=0;index<vertices.Count;index++)
                {
                    var v=vertices[index];
                    if(!ShowMarker(Anchor(v),selectedVertices.Contains(v)))continue;
                    if(v==selectedVertex)
                    {
                        var pen=new Pen(Brush("MutedBrush"),1/Zoom);
                        dc.DrawLine(pen,Anchor(v),new(v.InX,v.InY));dc.DrawLine(pen,Anchor(v),new(v.OutX,v.OutY));
                        foreach(var p in new[]{new Point(v.InX,v.InY),new Point(v.OutX,v.OutY)})
                            dc.DrawEllipse(Brush("PromptBrush"),pen,p,3/Zoom,3/Zoom);
                    }
                    dc.DrawEllipse(Brush(selectedVertices.Contains(v)?"PromptBrush":"PanelBrush"),new Pen(Brush(region.IsAlpha?"AccentBrush":"TextBrush"),1/Zoom),Anchor(v),3/Zoom,3/Zoom);
                }
            }
            if (region.IsLayerOutline && ShowsRegionAnchors(item))
            {
                dc.DrawGeometry(Brushes.White,new Pen(Brushes.Black,2/Zoom),LayerAnchorGeometry(region));
                if (item==activeRegion && EditDomain==RegionEditDomain.Vertices)
                    foreach (var vertex in PickableAnchors(region).Where(vertex=>vertex!=selectedVertex && selectedVertices.Contains(vertex)))
                        DrawLayerAnchor(dc,Anchor(vertex),true);
            }
            if(region.IsLayerOutline && item.Points && showRegionPoints && item==activeRegion &&
               EditDomain==RegionEditDomain.Vertices && selectedVertex is {} point)
            {
                var anchor=Anchor(point);
                DrawLayerTangent(dc,anchor,new(point.InX,point.InY));
                DrawLayerTangent(dc,anchor,new(point.OutX,point.OutY));
                DrawLayerAnchor(dc,anchor,true);
            }
            if(item.Lines)DrawSelectedCurve(dc,item);
            foreach(var span in region.TransferredSpans)
            {
                if(item.Points && showRegionPoints && item==activeRegion)
                foreach(var p in new[]{new Point(span.StartX,span.StartY),new Point(span.EndX,span.EndY)})
                    if(ShowMarker(p))dc.DrawEllipse(Brush("PromptBrush"),new Pen(Brush("PanelBrush"),1/Zoom),p,3/Zoom,3/Zoom);
            }
            if (opacity < 1) dc.Pop();
            dc.Pop();
        }
    }

    private IEnumerable<BezierVertex> PickableAnchors(BezierRegion region)
    {
        var all = LiveContours(region).SelectMany(c=>c.Vertices);
        if (anchorZoom != Zoom) { layerAnchors.Clear(); pickableAnchors.Clear(); anchorZoom = Zoom; }
        if (!region.IsLayerOutline || activeRegion?.Region==region) return all;
        if (pickableAnchors.TryGetValue(region.Id,out var kept)) return kept;
        kept = [];
        double spacing = 11 / Zoom;
        var cells = new Dictionary<(int,int),List<Point>>();
        foreach (var vertex in all)
        {
            var point = Anchor(vertex);
            int x = (int)Math.Floor(point.X / spacing), y = (int)Math.Floor(point.Y / spacing);
            bool crowded = false;
            for (int dx=-1; dx<=1 && !crowded; dx++)
                for (int dy=-1; dy<=1 && !crowded; dy++)
                    crowded = cells.TryGetValue((x+dx,y+dy),out var nearby) &&
                        nearby.Any(p=>(p-point).LengthSquared < spacing*spacing);
            if (crowded) continue;
            if (!cells.TryGetValue((x,y),out var bucket)) cells[(x,y)] = bucket = [];
            bucket.Add(point); kept.Add(vertex);
        }
        return pickableAnchors[region.Id] = kept;
    }

    private StreamGeometry LayerAnchorGeometry(BezierRegion region)
    {
        var anchors = PickableAnchors(region);
        string key=activeRegion?.Region==region?region.Id+"#active":region.Id;
        if (layerAnchors.TryGetValue(key,out var cached)) return cached;

        double radius = 4/Zoom;
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var context = geometry.Open())
        {
            foreach (var vertex in anchors)
            {
                double left=vertex.X-radius, right=vertex.X+radius;
                double top=vertex.Y-radius, bottom=vertex.Y+radius;
                context.BeginFigure(new(left,top),true,true);
                context.LineTo(new(right,top),true,false);
                context.LineTo(new(right,bottom),true,false);
                context.LineTo(new(left,bottom),true,false);
            }
        }
        geometry.Freeze();
        return layerAnchors[key] = geometry;
    }

    private void DrawLayerAnchor(DrawingContext dc, Point p, bool selected)
    {
        double radius=(selected?6.5:4)/Zoom;
        var box=new Rect(p.X-radius,p.Y-radius,2*radius,2*radius);
        dc.DrawRectangle(Brushes.White,new Pen(Brushes.Black,2/Zoom),box);
        if(selected)
            dc.DrawRectangle(Brushes.Black,null,new Rect(p.X-3/Zoom,p.Y-3/Zoom,6/Zoom,6/Zoom));
    }

    private void DrawLayerTangent(DrawingContext dc, Point anchor, Point handle)
    {
        dc.DrawLine(new Pen(Brushes.Black,3/Zoom),anchor,handle);
        dc.DrawLine(new Pen(Brushes.White,1.3/Zoom),anchor,handle);
        dc.DrawEllipse(Brushes.Black,new Pen(Brushes.White,2/Zoom),handle,4.5/Zoom,4.5/Zoom);
    }

    private StreamGeometry BoundaryGeometry(BezierRegion region,string kind)
    {
        if(regionLines.TryGetValue((region.Id,kind),out var found))return found;
        var geometry=new StreamGeometry();using(var c=geometry.Open())
        {
            if(kind=="transferred")foreach(var span in region.TransferredSpans)
            {c.BeginFigure(new(span.StartX,span.StartY),false,false);c.BezierTo(new(span.Control1X,span.Control1Y),new(span.Control2X,span.Control2Y),new(span.EndX,span.EndY),true,false);}
            else foreach(var contour in LiveContours(region))for(int i=0;i<contour.Vertices.Count;i++)
            {
                var a=contour.Vertices[i];if(a.EdgeKind!=kind)continue;
                var b=contour.Vertices[(i+1)%contour.Vertices.Count];
                c.BeginFigure(Anchor(a),false,false);c.BezierTo(new(a.OutX,a.OutY),new(b.InX,b.InY),Anchor(b),true,false);
            }
        }
        geometry.Freeze();regionLines[(region.Id,kind)]=geometry;return geometry;
    }

    private bool RegionMouseDown(MouseButtonEventArgs e)
    {
        if(e.ChangedButton is not (MouseButton.Left or MouseButton.Right) || !IsEnabled ||
           busy && !regionEditable)return false;
        var point=e.GetPosition(this);Focus();
        if(drawingRegion is {} draft)
        {
            if (e.ChangedButton != MouseButton.Left) return false;
            var vertices=draft.Region.Contours[0].Vertices;
            if(e.ClickCount==2 && vertices.Count>=3){CompleteRegion();e.Handled=true;return true;}
            var p=LocalPoint(draft,point);
            var hit=vertices.Select(v=>(Vertex:v, Distance:(point-ViewPoint(draft,v.X,v.Y)).LengthSquared))
                .Where(h=>h.Distance<=100).OrderBy(h=>h.Distance).FirstOrDefault();
            if(hit.Vertex!=null)BeginDrag(hit.Vertex,"anchor");
            else
            {
                var v=new BezierVertex{X=p.X,Y=p.Y,InX=p.X,InY=p.Y,OutX=p.X,OutY=p.Y};vertices.Add(v);
                BeginDrag(v,"out");
            }
            e.Handled=true;InvalidateVisual();return true;
        }
        if(PickingContours && regionEditable && activeRegion is {Lines:true,Region.IsEditable:true} target)
            return e.Handled = ContourMouseDown(target, point, e.ChangedButton);
        if (StartVertexGesture(point, e.ChangedButton, e.ClickCount, Keyboard.Modifiers))
        {
            e.Handled = true;
            return true;
        }
        if (e.ChangedButton != MouseButton.Left) return false;
        if(showRegionPoints && regionEditable && EditDomain==RegionEditDomain.Curves && activeRegion is {Region.IsEditable:true} curved)
        {
            if(selectedCurve is {} start && CurveEnd is {} end)
            {
                if((point-ViewPoint(curved,start.OutX,start.OutY)).Length<7){BeginDrag(start,"out");e.Handled=true;return true;}
                if((point-ViewPoint(curved,end.InX,end.InY)).Length<7){BeginDrag(end,"in");e.Handled=true;return true;}
            }
            if(PickEdge(point,Keyboard.Modifiers))return e.Handled=true;
        }
        return e.Handled = !busy && SelectRegionAt(point);
    }

    internal bool PickEdge(Point point,ModifierKeys modifiers)
    {
        if(EditDomain!=RegionEditDomain.Curves || activeRegion is not {Lines:true,Region.IsEditable:true} item ||
           FindCurve(item,point) is not {} hit)return false;
        SelectElement(hit,(modifiers&(ModifierKeys.Control|ModifierKeys.Shift))!=0,modifiers.HasFlag(ModifierKeys.Control));
        return true;
    }

    private bool SelectRegionAt(Point point)
    {
        foreach(var item in regions.Where(r=>!r.ReferenceOnly && (!r.Region.IsAlpha ||
            (r==activeRegion && r.Region.IsLayerOutline && regionEditable && showRegionPoints && EditDomain==RegionEditDomain.Regions)))
            .OrderBy(r=>FillGeometry(r.Region).Bounds.Width*FillGeometry(r.Region).Bounds.Height))
            if(FillGeometry(item.Region).FillContains(LocalPoint(item,point)))
            {activeRegion=item;ResetElementSelection();RegionSelected?.Invoke(item.Region.Id);ElementSelected?.Invoke();InvalidateVisual();return true;}
        return false;
    }

    internal void BeginDrag(BezierVertex v,string handle,bool preserveSelection=false)
    {
        BeginCutPreview();
        dragVertex=selectedVertex=v;
        if(EditDomain==RegionEditDomain.Vertices && !preserveSelection){selectedVertices.Clear();selectedVertices.Add(v);}
        dragHandle=handle;dragChanged=false;
        dragOriginal=new(v);
        dragAnchors=[];
        dragPeerAnchors.Clear();
        dragPeerHandles.Clear();
        if (handle=="anchor")
        {
            var anchors=WeldMembers(preserveSelection ? selectedVertices : [v]);
            if (activeRegion is { Region: { IsLayerOutline:true, IsFillerOutline:false, IsReconstructionShape:false } } item)
            {
                var ids=anchors.Select(anchor=>anchor.JunctionId).OfType<string>().ToHashSet();
                if (ids.Count>0)
                    foreach (var outline in WorkspaceOutlines())
                    {
                        var matches=outline.Contours.SelectMany(c=>c.Vertices)
                            .Where(anchor=>anchor.JunctionId is {} id && ids.Contains(id)).ToArray();
                        if (outline==item.Region) anchors.UnionWith(matches);
                        else if (matches.Length>0)
                            dragPeerAnchors.Add(outline,matches.Select(anchor=>(anchor,new VertexPosition(anchor))).ToArray());
                    }
            }
            dragAnchors=anchors.Select(anchor=>(anchor,new VertexPosition(anchor))).ToArray();
        }
        else if (activeRegion is {Region:{IsLayerOutline:true,IsFillerOutline:false,IsReconstructionShape:false}} owner)
        {
            var loop=owner.Region.Contours.FirstOrDefault(c=>c.Vertices.Contains(v));
            if (loop!=null)
            {
                var previous=(loop.Vertices.IndexOf(v)+loop.Vertices.Count-1)%loop.Vertices.Count;
                var edge=handle=="out" ? v : loop.Vertices[previous];
                if (edge.SeamId is {} seam)
                    foreach (var region in WorkspaceOutlines().Where(r=>r!=owner.Region))
                    foreach (var contour in region.Contours)
                    for (int i=0;i<contour.Vertices.Count;i++)
                    {
                        var start=contour.Vertices[i];
                        if (start.SeamId!=seam) continue;
                        bool outgoing=(handle=="out")==(start.SeamReverse==edge.SeamReverse);
                        var target=outgoing ? start : contour.Vertices[(i+1)%contour.Vertices.Count];
                        dragPeerHandles.Add((region,target,outgoing,outgoing ? new(target.OutX,target.OutY) : new(target.InX,target.InY)));
                    }
            }
        }
        CaptureMouse();InvalidateVisual();
        ElementSelected?.Invoke();
    }
    private bool RegionMouseMove(MouseEventArgs e)
    {
        if (UpdateVertexGesture(e.GetPosition(this))) { e.Handled = true; return true; }
        if(dragVertex == null || activeRegion is not {} item)return false;
        var p=LocalPoint(item,e.GetPosition(this));
        MoveRegionPoint(p);e.Handled=true;return true;
    }
    internal void MoveRegionPoint(Point p)
    {
        if(dragVertex is not {} v || activeRegion is not {} item)return;
        var previous=new VertexPosition(v);
        if(dragHandle=="anchor")
        {
            var delta = p - new Point(dragOriginal.X, dragOriginal.Y);
            double dx, dy;
            if (item.Region.IsLayerOutline)
            {
                var anchors=dragAnchors.Concat(dragPeerAnchors.Values.SelectMany(peers=>peers));
                dx = Math.Clamp(delta.X, -300000 - anchors.Min(a=>Math.Min(a.Original.X,Math.Min(a.Original.InX,a.Original.OutX))),
                    300000 - anchors.Max(a=>Math.Max(a.Original.X,Math.Max(a.Original.InX,a.Original.OutX))));
                dy = Math.Clamp(delta.Y, -300000 - anchors.Min(a=>Math.Min(a.Original.Y,Math.Min(a.Original.InY,a.Original.OutY))),
                    300000 - anchors.Max(a=>Math.Max(a.Original.Y,Math.Max(a.Original.InY,a.Original.OutY))));
            }
            else
            {
                dx = Math.Clamp(delta.X, Math.Min(0,-dragAnchors.Min(a=>a.Original.X)),
                    Math.Max(0,item.Bounds.Width - dragAnchors.Max(a=>a.Original.X)));
                dy = Math.Clamp(delta.Y, Math.Min(0,-dragAnchors.Min(a=>a.Original.Y)),
                    Math.Max(0,item.Bounds.Height - dragAnchors.Max(a=>a.Original.Y)));
            }
            foreach (var (vertex, original) in dragAnchors) original.Apply(vertex, dx, dy);
            MovePeerAnchors(dx,dy);
        }
        else
        {
            if(item.Region.IsLayerOutline)
            {
                double minX=-300000,maxX=300000,minY=-300000,maxY=300000;
                foreach (var (_,peer,_,_) in dragPeerHandles)
                {
                    minX=Math.Max(minX,-300000+v.X-peer.X);maxX=Math.Min(maxX,300000+v.X-peer.X);
                    minY=Math.Max(minY,-300000+v.Y-peer.Y);maxY=Math.Min(maxY,300000+v.Y-peer.Y);
                }
                if(drawingRegion!=null)
                {
                    minX=Math.Max(minX,2*v.X-maxX);maxX=Math.Min(maxX,2*v.X+300000);
                    minY=Math.Max(minY,2*v.Y-maxY);maxY=Math.Min(maxY,2*v.Y+300000);
                }
                p.X=Math.Clamp(p.X,minX,maxX);p.Y=Math.Clamp(p.Y,minY,maxY);
            }
            else
            {
                p.X=Math.Clamp(p.X,0,item.Bounds.Width);p.Y=Math.Clamp(p.Y,0,item.Bounds.Height);
            }
            if(dragHandle=="in"){v.InX=p.X;v.InY=p.Y;}
            else {v.OutX=p.X;v.OutY=p.Y;if(drawingRegion!=null){v.InX=2*v.X-p.X;v.InY=2*v.Y-p.Y;}}
            foreach (var (region,peer,outgoing,_) in dragPeerHandles)
            {
                var control=Anchor(peer)+(p-Anchor(v));
                if (outgoing) (peer.OutX,peer.OutY)=(control.X,control.Y);
                else (peer.InX,peer.InY)=(control.X,control.Y);
                InvalidateRegionGeometry(region.Id,false);
            }
        }
        dragChanged = new VertexPosition(v) != dragOriginal;
        InvalidateRegionGeometry(item.Region.Id);InvalidateVisual();
        if(drawingRegion==null && previous!=new VertexPosition(v))
        {
            FillEditPoint=new(item.Bounds.X+p.X,item.Bounds.Y+p.Y);
            DragGeometryChanged?.Invoke(item.Region);
        }
    }

    private void MovePeerAnchors(double dx, double dy)
    {
        foreach (var (outline, anchors) in dragPeerAnchors)
        {
            foreach (var (vertex, original) in anchors) original.Apply(vertex,dx,dy);
            InvalidateRegionGeometry(outline.Id,false);
        }
    }

    private void CancelVertexDrag()
    {
        if(dragVertex!=null)DragGeometryChanged?.Invoke(null);
        if (dragChanged && dragVertex is {} v)
        {
            if (dragAnchors.Length == 0) dragOriginal.Apply(v);
            else foreach (var (vertex, original) in dragAnchors) original.Apply(vertex);
            MovePeerAnchors(0,0);
            foreach (var (region,peer,outgoing,p) in dragPeerHandles)
            {
                if (outgoing) (peer.OutX,peer.OutY)=(p.X,p.Y);
                else (peer.InX,peer.InY)=(p.X,p.Y);
                InvalidateRegionGeometry(region.Id,false);
            }
            if (activeRegion != null) InvalidateRegionGeometry(activeRegion.Region.Id);
        }
        dragVertex = null;
        dragAnchors = [];
        dragPeerAnchors.Clear();
        dragPeerHandles.Clear();
        dragChanged = false;
        ClearVertexGesture();
    }
    internal void FinishRegionDrag()
    {
        if(dragVertex==null)return;dragVertex=null;dragAnchors=[];
        DragGeometryChanged?.Invoke(null);
        var peers=dragPeerAnchors.Keys.Union(dragPeerHandles.Select(p=>p.Region)).ToArray();
        dragPeerAnchors.Clear();
        dragPeerHandles.Clear();
        if(dragChanged && drawingRegion==null)
        {
            foreach (var outline in peers)
            {
                outline.Edited=true;
                outline.TransferredSpans.Clear();
                outline.HistoryRevision++;
                LinkedOutlineEdited?.Invoke(outline.LayerId);
            }
            CommitGeometryChange();
        }
        dragChanged=false;
    }
    internal void CompleteRegion()
    {
        if(drawingRegion is not {} item || item.Region.Contours[0].Vertices.Count<3)return;
        drawingRegion=null;dragVertex=null;Cursor=Cursors.Hand;
        item.Region.Edited=true;RegionCreated?.Invoke(item.Region);InvalidateVisual();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.Key==Key.Escape)
        {
            CancelFillPlacement();CancelDrawing();e.Handled=true;
        }
        else if(e.Key==Key.Enter && drawingRegion!=null){CompleteRegion();e.Handled=true;}
        else if(e.Key==Key.Delete && regionEditable && vertexGesture==null){DeleteRegionSelection();e.Handled=true;}
        base.OnKeyDown(e);
    }

    private (BezierContour Contour,int Edge,double Parameter)? NearestEdge(RegionItem item,Point point,double radius,bool interiorOnly)
    {
        BezierContour? hit=null;
        int edge=-1;
        double best=radius*radius, parameter=0;
        foreach (var contour in item.Region.Contours)
        for (int i=0;i<contour.Vertices.Count;i++)
        {
            var a=contour.Vertices[i];var b=contour.Vertices[(i+1)%contour.Vertices.Count];
            void Visit(Point p,Point q,Point r,Point s,double lo,double hi,int depth)
            {
                var bounds=new Rect(p,s);bounds.Union(q);bounds.Union(r);bounds.Inflate(radius,radius);
                if (!bounds.Contains(point)) return;
                var chord=s-p;
                if (depth>=18 || ((q-(p+chord/3)).LengthSquared<=.0625 && (r-(p+chord*2/3)).LengthSquared<=.0625))
                {
                    double u=chord.LengthSquared==0 ? 0 : Math.Clamp(Vector.Multiply(point-p,chord)/chord.LengthSquared,0,1);
                    double distance=(point-(p+u*chord)).LengthSquared;
                    double t=lo+(hi-lo)*u;
                    if (distance<best && (!interiorOnly || t>0 && t<1)) { best=distance;hit=contour;edge=i;parameter=t; }
                    return;
                }
                var pq=p+(q-p)/2;var qr=q+(r-q)/2;var rs=r+(s-r)/2;
                var left=pq+(qr-pq)/2;var right=qr+(rs-qr)/2;var mid=left+(right-left)/2;
                Visit(p,pq,left,mid,lo,(lo+hi)/2,depth+1);
                Visit(mid,right,rs,s,(lo+hi)/2,hi,depth+1);
            }
            Visit(ViewPoint(item,a.X,a.Y), ViewPoint(item,a.OutX,a.OutY), ViewPoint(item,b.InX,b.InY),
                ViewPoint(item,b.X,b.Y),0,1,0);
        }
        return hit==null ? null : (hit,edge,parameter);
    }

    internal bool InsertVertex(RegionItem item, Point point)
    {
        if (!regionEditable || !item.Region.IsEditable || NearestEdge(item,point,8,true) is not {} picked) return false;
        var (hit,edge,parameter)=picked;
        var start=hit.Vertices[edge];
        string? seam=start.SeamId;
        string? nextSeam=seam==null ? null : (seam.StartsWith("divide-",StringComparison.Ordinal)?"divide-":"")+Guid.NewGuid().ToString("N");
        string? junction=seam==null ? null : (seam.StartsWith("divide-",StringComparison.Ordinal)?"contact-":"")+Guid.NewGuid().ToString("N");
        var peers=(seam==null ? Enumerable.Empty<BezierRegion>() : WorkspaceOutlines().Where(r=>r!=item.Region))
            .SelectMany(region=>region.Contours.SelectMany(loop=>loop.Vertices.Where(v=>v.SeamId==seam)
                .Select(v=>(region,loop,v)))).ToList();
        if (seam!=null && peers.Count==0) return false;
        BezierVertex Split(BezierContour loop, int index, double t)
        {
            var a=loop.Vertices[index];var b=loop.Vertices[(index+1)%loop.Vertices.Count];
            Point Mix(Point p,Point q)=>p+(q-p)*t;
            var p=Mix(Anchor(a),new(a.OutX,a.OutY));var q=Mix(new(a.OutX,a.OutY),new(b.InX,b.InY));var r=Mix(new(b.InX,b.InY),Anchor(b));
            var left=Mix(p,q);var right=Mix(q,r);var middle=Mix(left,right);
            a.OutX=p.X;a.OutY=p.Y;b.InX=r.X;b.InY=r.Y;
            var inserted=new BezierVertex { X=middle.X,Y=middle.Y,InX=left.X,InY=left.Y,OutX=right.X,OutY=right.Y,
                EdgeKind=a.EdgeKind,JunctionId=junction,SeamReverse=a.SeamReverse,SeamId=a.SeamReverse?seam:nextSeam };
            a.SeamId=a.SeamReverse?nextSeam:seam;
            loop.Vertices.Insert(index+1,inserted);
            return inserted;
        }
        ActivateVertexTarget(item);
        var selected=Split(hit,edge,parameter);
        foreach (var (region,loop,v) in peers)
        {
            Split(loop,loop.Vertices.IndexOf(v),start.SeamReverse==v.SeamReverse?parameter:1-parameter);
            region.Edited=true;region.TransferredSpans.Clear();region.HistoryRevision++;
            InvalidateRegionGeometry(region.Id,false);LinkedOutlineEdited?.Invoke(region.LayerId);
        }
        if(seam!=null && nextSeam!=null)SharedEdgeSplit?.Invoke(seam,nextSeam);
        SelectElements([selected],false);
        FillEditPoint=new(item.Bounds.X+selected.X,item.Bounds.Y+selected.Y);
        CommitGeometryChange();
        return true;
    }
}
