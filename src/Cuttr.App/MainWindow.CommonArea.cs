using System.Windows;
using System.Windows.Controls;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private BezierRegion? commonAreaOutline;
    private long commonOutlineRevision;
    private string? commonSelection;

    private HashSet<string> SelectedCommonOutlineAnchors(SourceLayer owner, BezierRegion outline)
    {
        var anchors=imageCanvas.SelectedVertices;
        if(imageCanvas.EditDomain!=RegionEditDomain.Vertices || anchors.Count==0)return [];
        if(imageCanvas.ActiveRegionId==outline.Id)return anchors.Select(v=>v.Id).ToHashSet();
        if(owner.FillerOutline is not {} fill || imageCanvas.ActiveRegionId!=fill.Id)return [];

        // Fill and outline markers can occupy exactly the same point on the same layer.
        // Resolve the hit here so dragging a fill anchor still edits only the fill.
        var byPoint=outline.Contours.SelectMany(c=>c.Vertices).ToLookup(v=>(v.X,v.Y));
        var selected=new HashSet<string>();
        foreach(var anchor in anchors)
        {
            var matches=byPoint[(anchor.X,anchor.Y)].ToArray();
            if(matches.Length==0)return [];
            // Separate loops can meet at a single registered junction. Offer every
            // incident stitch there, while keeping unrelated coincident cuts distinct.
            if(matches.Length>1 && (matches[0].JunctionId==null || matches.Any(v=>v.JunctionId!=matches[0].JunctionId)))return [];
            selected.UnionWith(matches.Select(v=>v.Id));
        }
        return selected;
    }

    private void RefreshCommonArea()
    {
        if(commonPage.Content is not ScrollViewer scroll)return;
        var owner=document?.Layers.Find(l=>l.Id==selectedLayerId);
        var outline=owner?.LayerOutline;
        bool edges=outline!=null && imageCanvas.ActiveRegionId==outline.Id && imageCanvas.EditDomain==RegionEditDomain.Curves;
        var selected=edges ? imageCanvas.SelectedCurves.Select(v=>v.Id).ToHashSet()
            : owner!=null && outline!=null ? SelectedCommonOutlineAnchors(owner,outline) : [];
        if(owner==null || outline==null || owner.IsInitialImage || selected.Count==0)
        {
            commonPage.IsEnabled=false;
            scroll.Content=null;
            commonAreaOutline=null;
            return;
        }

        string key=(edges?"edges/":"anchors/")+string.Join("/",selected.Order());
        if(ReferenceEquals(commonAreaOutline,outline) && commonOutlineRevision==outline.HistoryRevision && commonSelection==key)return;
        commonAreaOutline=outline;
        commonOutlineRevision=outline.HistoryRevision;
        commonSelection=key;
        var candidates=outline.Contours.SelectMany(c=>c.Vertices.Select((a,i)=>
            (A:a,B:c.Vertices[(i+1)%c.Vertices.Count])))
            .Where(s=>s.A.SeamId!=null && (selected.Contains(s.A.Id) || !edges && selected.Contains(s.B.Id))).ToList();
        var ids=candidates.Select(s=>s.A.SeamId!).ToHashSet();
        var neighbors=document!.Layers.Where(l=>l!=owner && !l.IsInitialImage && l.LayerOutline!=null)
            .SelectMany(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
                .Where(v=>v.SeamId!=null && ids.Contains(v.SeamId)).Select(v=>(Id:v.SeamId!,Layer:l)))
            .ToLookup(p=>p.Id,p=>p.Layer);
        var paired=candidates.Where(s=>neighbors[s.A.SeamId!].Count()==1).ToList();
        bool eligible=edges ? selected.SetEquals(paired.Select(s=>s.A.Id))
            : selected.IsSubsetOf(paired.SelectMany(s=>new[]{s.A.Id,s.B.Id}));
        commonPage.IsEnabled=eligible;
        if(!eligible){scroll.Content=null;return;}

        var panel=new StackPanel();
        if(edges)
        {
            foreach(var (a,b) in paired)
            {
                var seam=a.SeamId!;
                var peer=neighbors[seam].Single();
                var x=owner.Left+(a.X+b.X)/2;
                var y=owner.Top+(a.Y+b.Y)/2;
                panel.Children.Add(Text($"{peer.Name}  ({x:0}, {y:0})",13));
                AddEdgeExtrusion(panel,owner,seam);
            }
            scroll.Content=panel;
            return;
        }
        var header=new DockPanel();
        var help=HelpIcon(L.Get("AcHelp"));DockPanel.SetDock(help,Dock.Right);header.Children.Add(help);
        header.Children.Add(Text(L.Get("AcLimb"),13));panel.Children.Add(header);
        var choices=new Dictionary<string,CheckBox>();
        foreach(var (a,b) in paired.DistinctBy(edge=>edge.A.SeamId))
        {
            string seam=a.SeamId!;
            // The midpoint distinguishes two adjoining stitches to the same neighbor.
            var x=owner.Left+(a.X+b.X)/2;var y=owner.Top+(a.Y+b.Y)/2;
            var peer=neighbors[seam].First();
            string label=$"{peer.Name}  ({x:0}, {y:0})";
            bool active=new[]{a,b}.Where(v=>selected.Contains(v.Id)).Any(v=>
                owner.CommonAreas?.GetValueOrDefault(v.Id)?.Seams.Contains(seam)==true);
            var choice=new CheckBox{Content=label,IsChecked=active,Margin=new(0,3,0,3)};
            Identify(choice,label);panel.Children.Add(choice);choices.Add(seam,choice);
        }
        var values=selected.Select(id=>owner.CommonAreas?.GetValueOrDefault(id)).FirstOrDefault(v=>v!=null);
        Slider Length(string label,int minimum,double initial)
        {
            var row=new DockPanel{Margin=new(0,8,0,2)};
            var number=Text(initial.ToString("0"),12);DockPanel.SetDock(number,Dock.Right);row.Children.Add(number);
            row.Children.Add(Text(label,12));panel.Children.Add(row);
            var slider=new Slider{Minimum=minimum,Maximum=256,Value=initial,TickFrequency=1,IsSnapToTickEnabled=true};
            Identify(slider,label);panel.Children.Add(slider);
            slider.ValueChanged+=(_,_)=>number.Text=slider.Value.ToString("0");
            return slider;
        }
        var range=Length(L.Get("AcRang"),1,values?.Range??12);
        var feather=Length(L.Get("AcFthr"),0,values?.Feather??6);
        feather.Maximum=range.Value;
        range.ValueChanged+=(_,_)=>feather.Maximum=range.Value;
        void Sync()=>range.IsEnabled=feather.IsEnabled=choices.Values.Any(c=>c.IsChecked==true);
        foreach(var choice in choices.Values){choice.Checked+=(_,_)=>Sync();choice.Unchecked+=(_,_)=>Sync();}
        Sync();
        var apply=Button(L.Get("AcAppl"), async ()=>
        {
            if(document==null || busy || selectedLayerId!=owner.Id)return;
            var sameLimbSeams=choices.Where(c=>c.Value.IsChecked==true).Select(c=>c.Key).ToArray();
            var options=new{layerId=owner.Id,anchorIds=selected.ToArray(),sameLimbSeams,range=range.Value,feather=feather.Value};
            await RunBusy(L.Get("AcAppl"),async token=>
            {
                var state=snapshot;
                var request=await Task.Run(()=>HistoryCodec.Restore(state),token);
                var updated=await SendCalculation("set_anchor_common_area",request,token,options);
                token.ThrowIfCancellationRequested();
                ApplyWorkspaceCurves(updated);MarkEdited(false);RefreshList();
            },allowEditing:true);
        });
        apply.IsEnabled=!busy;
        apply.Tag=(Func<bool>)(()=>true);
        calculationButtons.Add(new(apply));
        panel.Children.Add(apply);scroll.Content=panel;
    }

    private void AddEdgeExtrusion(Panel panel,SourceLayer owner,string seam)
    {
        var distance=new Slider { Minimum=0, Maximum=256, TickFrequency=1, IsSnapToTickEnabled=true,
            Value=owner.CommonEdgeWidths?.GetValueOrDefault(seam,30)??30 };
        var row=new DockPanel { Margin=new(0,6,0,2) };
        var value=Text(distance.Value.ToString("0"),12);
        DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
        var help=HelpIcon(L.Get("EdFade"));DockPanel.SetDock(help,Dock.Right);row.Children.Add(help);
        row.Children.Add(Text(L.Get("EdDist"),12));panel.Children.Add(row);
        Identify(distance,L.Get("EdDist"));
        distance.ValueChanged+=(_,_)=>value.Text=distance.Value.ToString("0");
        panel.Children.Add(distance);
        var apply=Button(L.Get("EdExtr"),async ()=>
        {
            if(busy || document==null || selectedLayerId!=owner.Id)return;
            var options=new {layerId=owner.Id,seamId=seam,distance=distance.Value};
            await RunBusy(L.Get("EdExtr"),async token=>
            {
                var state=snapshot;
                var request=await Task.Run(()=>HistoryCodec.Restore(state),token);
                var updated=await SendCalculation("extrude_common_edge",request,token,options);
                token.ThrowIfCancellationRequested();
                ApplyWorkspaceCurves(updated);MarkEdited(false);RefreshList();
            },allowEditing:true);
        });
        apply.IsEnabled=!busy;
        apply.Tag=(Func<bool>)(()=>true);
        calculationButtons.Add(new(apply));
        panel.Children.Add(apply);
    }
}
