using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Cuttr.App.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private TextBox? anchorDetails;
    private bool anchorInspectorExpanded;
    private double anchorReportHeight=double.NaN;
    private Action? updateAnchorActions;

    private void AddAnchorInspector(BezierRegion shape)
    {
        var report=BuildAnchorReport(shape);
        var section=new Expander { Header=L.Get("AdHead"), Content=report, Margin=new(0,8,0,0),
            IsExpanded=anchorInspectorExpanded };
        section.Expanded+=(_,_)=>{anchorInspectorExpanded=true;RefreshAnchorInspector();};
        section.Collapsed+=(_,_)=>anchorInspectorExpanded=false;
        inspector.Children.Add(section);
    }

    private FrameworkElement BuildAnchorReport(BezierRegion shape)
    {
        anchorDetails = new TextBox
        {
            Tag=shape, IsReadOnly=true, IsUndoEnabled=false, TextWrapping=TextWrapping.Wrap,
            FontFamily=new System.Windows.Media.FontFamily("Consolas"), FontSize=12, Padding=new(6),
            BorderThickness=new(0), VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
        };
        Identify(anchorDetails,L.Get("AdHead"));
        var report=new DockPanel { MinHeight=shape.IsReconstructionShape?80:150, Height=anchorReportHeight };
        if(double.IsNaN(anchorReportHeight))
        {
            if(shape.IsReconstructionShape)report.Height=190;
            else report.SetBinding(HeightProperty,new Binding(nameof(ScrollViewer.ViewportHeight)){Source=debugPage.Content});
        }
        var grip=new Thumb { Style=(Style)FindResource("AnchorReportGrip") };
        Identify(grip,L.Get("ASJy6s"));
        L.Set(grip,"ToolTip",L.Get("ASJy6s"));
        void Resize(double delta) => report.Height=anchorReportHeight=Math.Max(report.MinHeight,report.ActualHeight+delta);
        grip.DragDelta+=(_,e)=>Resize(e.VerticalChange);
        grip.KeyDown+=(_,e)=>
        {
            if(e.Key is not (Key.Up or Key.Down))return;
            Resize(e.Key==Key.Up?-16:16);
            e.Handled=true;
        };
        DockPanel.SetDock(grip,Dock.Bottom);
        report.Children.Add(grip);
        if(!shape.IsReconstructionShape)
        {
            var anchorActions=BuildAnchorActions(document!.Layers.Single(l=>l.Id==shape.LayerId));
            DockPanel.SetDock(anchorActions,Dock.Top);
            report.Children.Add(anchorActions);
        }
        report.Children.Add(anchorDetails);
        RefreshAnchorInspector();
        return report;
    }

    private void RefreshAnchorInspector()
    {
        RefreshCommonArea();
        if (anchorDetails is not { Tag:BezierRegion target } details ||
            !(target.IsReconstructionShape ? anchorInspectorExpanded : debugPage.IsSelected)) return;
        var anchors = imageCanvas.SelectedVertices;
        var region = imageCanvas.DisplayedRegions.FirstOrDefault(r=>r.Region.Id==imageCanvas.ActiveRegionId)?.Region;
        var owner = document?.Layers.Find(l=>l.Id==selectedLayerId);
        updateAnchorActions?.Invoke();
        if (owner==null || region==null || region.LayerId!=target.LayerId || owner.Id!=region.LayerId ||
            (target.IsReconstructionShape && region.Id!=target.Id) ||
            imageCanvas.EditDomain!=RegionEditDomain.Vertices || anchors.Count==0)
        {
            details.Text=owner==null?L.Get("AdPick"):"Layer ID  "+owner.Id+"\n"+L.Get("AdPick");
            return;
        }

        bool outline = region==owner.LayerOutline;
        var nodes = anchors.Select(v=>v.JunctionId).OfType<string>().ToHashSet();
        var peers = (outline && nodes.Count>0 ? document!.Layers.Where(l=>l!=owner && !l.IsInitialImage && l.LayerOutline!=null)
            : Enumerable.Empty<SourceLayer>())
            .SelectMany(l=>l.LayerOutline!.Contours.SelectMany(c=>c.Vertices)
                .Where(v=>v.JunctionId!=null && nodes.Contains(v.JunctionId)).Select(v=>(Layer:l, Anchor:v)))
            .ToLookup(p=>p.Anchor.JunctionId!);

        var text = new StringBuilder().Append("Layer ID  ").AppendLine(owner.Id).Append(owner.Name).Append(" · ")
            .AppendLine(L.Get(outline ? "AdOutl" : region.IsFillerOutline ? "AdFill" : "RcFill"));
        var anchorLabel=L.Get("AdAnId");var junctionLabel=L.Get("AdJoin");var weldLabel=L.Get("AdWeld");
        var noJunction=L.Get("AdNone");var independent=L.Get("AdIndp");
        foreach (var vertex in anchors)
        {
            text.AppendLine().Append(anchorLabel).Append("  ").AppendLine(vertex.Id);
            if (vertex.WeldId is {} weld) text.Append(weldLabel).Append("  ").AppendLine(weld);
            if (!outline) { text.AppendLine(independent); continue; }
            if (vertex.JunctionId is not {} junction) { text.AppendLine(noJunction); continue; }
            text.Append(junctionLabel).Append("  ").AppendLine(junction);
            var matches=peers[junction];
            if (!matches.Any()) text.AppendLine(L.Get("AdMiss"));
            foreach (var peer in matches)
            {
                text.Append("↔ ").Append(peer.Layer.Name).Append(" · ").Append(anchorLabel).Append("  ").AppendLine(peer.Anchor.Id);
                var dx=(peer.Layer.Left+peer.Anchor.X)-(owner.Left+vertex.X);
                var dy=(peer.Layer.Top+peer.Anchor.Y)-(owner.Top+vertex.Y);
                if (Math.Abs(dx)>1e-6 || Math.Abs(dy)>1e-6)
                    text.AppendLine(L.Format("AdDiff",dx,dy));
            }
        }
        var report=text.ToString().TrimEnd();
        if (details.Text!=report) details.Text=report;
    }

    private WrapPanel BuildAnchorActions(SourceLayer owner)
    {
        var bar=new WrapPanel { Margin=new(0,0,0,6) };
        Button ActionButton(string key,Action action)
        {
            var button=Button(L.Get(key),action);
            button.Padding=new(7,4,7,4);
            button.FontSize=11;
            bar.Children.Add(button);
            return button;
        }
        BezierRegion? ActiveShape()
        {
            var id=imageCanvas.ActiveRegionId;
            if(id==null)return null;
            if(owner.FillerOutline?.Id==id)return owner.FillerOutline;
            return owner.LayerOutline?.Id==id ? owner.LayerOutline : null;
        }
        var select=ActionButton("RCSa02",imageCanvas.SelectAllElements);
        var merge=ActionButton("AncMrg",()=>imageCanvas.MergeAnchors(imageCanvas.SelectedVertices));
        var area=ActionButton("AncAre",imageCanvas.OpenMergeAreaAtSelection);
        var delete=ActionButton("RCur06",()=>imageCanvas.DeleteRegionSelection());
        var smooth=ActionButton("SmAnch",()=>{if(ActiveShape() is {} shape)_=SimplifyLayerShape(owner,shape);});
        updateAnchorActions=()=>
        {
            var shape=ActiveShape();
            bool editing=shape!=null && imageCanvas.EditDomain==RegionEditDomain.Vertices && !InteractionBlocked;
            select.IsEnabled=editing;
            merge.IsEnabled=editing && imageCanvas.CanMergeAnchors(imageCanvas.SelectedVertices);
            area.IsEnabled=editing && imageCanvas.SelectedVertex!=null;
            delete.IsEnabled=editing && imageCanvas.CanDeleteRegionSelection;
            smooth.IsEnabled=!busy && shape!=null && shape.Contours.Sum(c=>c.Vertices.Count)>4;
        };
        return bar;
    }
}
