using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    private HashSet<BezierVertex> WeldMembers(IEnumerable<BezierVertex> anchors,bool includeJunctions=false)
    {
        var result=anchors.ToHashSet();
        var welds=result.Select(v=>v.WeldId).OfType<string>().ToHashSet();
        var junctions=includeJunctions ? result.Select(v=>v.JunctionId).OfType<string>().ToHashSet() : [];
        if((welds.Count>0 || junctions.Count>0) && activeRegion is {} item)
            result.UnionWith(item.Region.Contours.SelectMany(c=>c.Vertices)
                .Where(v=>v.WeldId is {} weld && welds.Contains(weld) || v.JunctionId is {} junction && junctions.Contains(junction)));
        return result;
    }

    internal bool CanMergeAnchors(IEnumerable<BezierVertex> anchors)
    {
        if(!regionEditable || activeRegion is not {Region.IsEditable:true} item || EditDomain!=RegionEditDomain.Vertices)return false;
        var selected=WeldMembers(anchors,includeJunctions:true);
        return selected.Count>=2 && item.Region.Contours.All(c=>c.Vertices.Count==0 || !c.Vertices.All(selected.Contains));
    }

    internal bool MergeAnchors(IEnumerable<BezierVertex> anchors,bool wholeArea=false)
    {
        var selected=WeldMembers(anchors,includeJunctions:true);
        if(!CanMergeAnchors(selected))return false;
        BeginCutPreview();
        var region=activeRegion!.Region;
        var center=new Point(selected.Average(v=>v.X),selected.Average(v=>v.Y));
        var runs=new List<(BezierContour Loop,List<BezierVertex> Points)>();
        foreach(var loop in region.Contours)
        {
            var points=loop.Vertices;
            int pivot=points.FindIndex(v=>!selected.Contains(v));
            List<BezierVertex>? run=null;
            for(int step=1;step<=points.Count;step++)
            {
                var point=points[(pivot+step)%points.Count];
                if(!selected.Contains(point)){run=null;continue;}
                if(run==null){run=[];runs.Add((loop,run));}
                run.Add(point);
            }
        }
        bool join=wholeArea || selected.Count==2 || runs.All(r=>r.Points.Count==1) ||
            selected.Where(v=>v.JunctionId!=null).GroupBy(v=>v.JunctionId).Any(g=>g.Count()>1);
        string weld=Guid.NewGuid().ToString("N");
        var kept=new List<BezierVertex>();
        foreach(var (loop,points) in runs)
        {
            var dest=join?center:new Point(points.Average(v=>v.X),points.Average(v=>v.Y));
            var first=points[0];var last=points[^1];
            // Shared edges carry separate incoming/outgoing incidences. Preserve their identifiers.
            bool linked=points.Any(v=>v.JunctionId!=null || v.WeldId!=null || v.SeamId!=null);
            if(linked)
            {
                var joint=join?weld:Guid.NewGuid().ToString("N");
                foreach(var v in points)
                {
                    new VertexPosition(v).Apply(v,dest.X-v.X,dest.Y-v.Y);
                    v.WeldId=joint;kept.Add(v);
                }
                continue;
            }
            var outgoing=new Vector(last.OutX-last.X,last.OutY-last.Y);
            new VertexPosition(first).Apply(first,dest.X-first.X,dest.Y-first.Y);
            first.OutX=dest.X+outgoing.X;first.OutY=dest.Y+outgoing.Y;first.EdgeKind=last.EdgeKind;
            if(join && runs.Count>1)first.WeldId=weld;
            var removed=points.Skip(1).ToHashSet();loop.Vertices.RemoveAll(removed.Contains);
            kept.Add(first);
        }
        SelectElements(kept,false);CommitGeometryChange();return true;
    }

    private (RegionItem Item,Point Center,double Radius)? mergeArea;
    private double lastMergeRadius=24;
    internal void OpenMergeAreaAtSelection()
    {
        if(activeRegion is {} item && SelectedVertex is {} anchor)
            OpenMergeArea(ViewPoint(item,anchor.X,anchor.Y));
    }

    private void OpenMergeArea(Point view)
    {
        if(activeRegion is not {} item)return;
        var center=LocalPoint(item,view);
        var dialog=new Window{Title="Merge area",Owner=Window.GetWindow(this),Width=270,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        LicenseWindowParts.ApplyTheme(dialog);
        var panel=new StackPanel{Margin=new(12)};dialog.Content=panel;
        panel.Children.Add(new TextBlock{Text="Radius (source pixels)"});
        var radius=new TextBox{Text=lastMergeRadius.ToString(System.Globalization.CultureInfo.CurrentCulture)};
        panel.Children.Add(radius);
        var count=new TextBlock{Margin=new(0,8,0,8)};panel.Children.Add(count);
        var apply=new Button{Content="Merge anchors",IsDefault=true};panel.Children.Add(apply);
        panel.Children.Add(new Button{Content="Cancel",IsCancel=true});
        List<BezierVertex> hits=[];
        void Refresh()
        {
            hits.Clear();mergeArea=null;
            if(double.TryParse(radius.Text,out var r) && double.IsFinite(r) && r>0 && r<=300000)
            {
                mergeArea=(item,center,r);
                hits=item.Region.Contours.SelectMany(c=>c.Vertices).Where(v=>(Anchor(v)-center).Length<=r).ToList();
            }
            count.Text=$"{hits.Count} anchors";apply.IsEnabled=CanMergeAnchors(hits);InvalidateVisual();
        }
        radius.TextChanged+=(_,_)=>Refresh();
        apply.Click+=(_,_)=>dialog.DialogResult=true;
        Refresh();
        try
        {
            if(dialog.ShowDialog()==true && mergeArea is {} area && activeRegion?.Region==item.Region)
            {lastMergeRadius=area.Radius;MergeAnchors(hits,true);}
        }
        finally{mergeArea=null;InvalidateVisual();}
    }
    private void DrawMergeArea(DrawingContext dc)
    {
        if(mergeArea is not {} area)return;
        var center=ViewPoint(area.Item,area.Center.X,area.Center.Y);double r=area.Radius*Zoom;
        dc.DrawEllipse(null,new Pen(Brushes.Black,3),center,r,r);
        dc.DrawEllipse(null,new Pen(Brushes.White,1),center,r,r);
    }
}
