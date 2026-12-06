using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Cuttr.App;

public partial class MainWindow
{
    private StackPanel regionFittingSettings = null!;
    private string? fitSessionId;
    private int fitGeometryRevision;
    private int fitLastSequence = -1;
    private readonly Dictionary<string,List<BezierContour>> fitShadow = [];
    private FitFrame? fitPending;
    private bool fitDispatchQueued;
    private readonly object fitGate = new();
    private bool fittingSession;
    private void BuildRegionFittingEditor(Panel panel,SourceLayer layer)
    {
        if(document is not {} doc)return;
        if(regionFittingSettings.Parent is Panel previous)previous.Children.Remove(regionFittingSettings);
        var content=new StackPanel();content.Children.Add(regionFittingSettings);
        RefreshCollapseSettings();
        var actions=new WrapPanel{Margin=new(0,4,0,0)};
        var fit=AsyncButton(L.Get("RFitGo"),()=>FitCachedRegions(layer.Id),L.Get("RFitHp"));
        fit.IsEnabled=!busy && doc.SourceRegions.Any(r=>r.LayerId==layer.Id && !r.IsAlpha && !r.Deleted && r.Contours.Count>0);
        Identify(fit,L.Get("RFitGo"));actions.Children.Add(fit);
        var reset=Button(L.Get("RFitRt"),()=>ResetFittedRegions(layer.Id),L.Get("RFitRH"));
        reset.IsEnabled=!busy && doc.SourceRegions.Any(r=>r.LayerId==layer.Id && !r.IsAlpha && !r.Deleted && r.UncollapsedContours.Count>0);
        reset.Margin=new(4,0,0,0);actions.Children.Add(reset);
        content.Children.Add(actions);
        if(fittingSession)
        {
            var session=new WrapPanel{Margin=new(0,8,0,0)};
            session.Children.Add(Button(L.Get("RFitPa"),()=>worker.SendFitControl(fitSessionId!,"pause"),L.Get("RFitPH")));
            session.Children.Add(Button(L.Get("RFitRe"),()=>worker.SendFitControl(fitSessionId!,"resume"),L.Get("RFitEH")));
            session.Children.Add(Button(L.Get("RFitKp"),()=>worker.SendFitControl(fitSessionId!,"keep"),L.Get("RFitKH")));
            session.Children.Add(Button(L.Get("RFitCn"),()=>worker.SendFitControl(fitSessionId!,"cancel"),L.Get("RFitCH")));
            foreach(Button child in session.Children)child.Margin=new(0,0,6,4);
            content.Children.Add(session);
        }
        var reports=doc.SourceRegions.Where(r=>r.LayerId==layer.Id && r.IsAlpha && !r.IsRejected).Select(r=>r.CollapseReport).OfType<CollapseReport>().Where(r=>r.WasRun || r.Iterations>0).ToArray();
        if(reports.Length>0)
        {
            var report=reports[0];var result=Text(FittingReportText(report),11,report.ChangedRegions==0?"WarningBrush":"MutedBrush");
            result.TextWrapping=TextWrapping.Wrap;result.Margin=new(0,8,0,0);content.Children.Add(result);
            if(report.Issues.Count>0)
            {
                var issue=report.Issues[0];
                var link=Button(issue.Message,()=>{if(issue.RegionIds.Count>0)imageCanvas.SelectRegion(issue.RegionIds[0]);});
                link.Margin=new(0,6,0,0);content.Children.Add(link);
            }
        }
        panel.Children.Add(L.With(new Expander{Content=content,IsExpanded=true,Foreground=B("TextBrush"),Margin=new(0,0,0,8)},"Header",L.Get("RFitNm")));
    }
    private static string FittingReportText(CollapseReport report)
    {
        if(report.Issues.Any(i=>i.Kind=="blocked") || report.Reasons.ContainsKey("topology"))
            return L.Format("RFitSt",Math.Max(1,report.Unresolved));
        if(report.ChangedRegions==0)return L.Get("RFitNv");
        return L.Format("RFitSe",report.ChangedRegions);
    }
    private async Task FitCachedRegions(string layerId)
    {
        if(busy || document==null || mode=="Output" || !CollapseFieldsValid)return;
        var selected=imageCanvas.ActiveRegionId;
        var request=Json.Decode<Document>(Json.Encode(document));
        fitSessionId=Guid.NewGuid().ToString("N");
        fitGeometryRevision++;fitLastSequence=-1;fitShadow.Clear();fitPending=null;
        fittingSession=true;RefreshInspector();
        worker.FitFrame+=OnFitFrame;
        try
        {
            await RunBusy(L.Get("RFitGo"),async token=>
            {
                var result=await worker.Send<FitResult>("fit_regions",request,token:token,options:new
                {
                    layerId,sessionId=fitSessionId,geometryRevision=fitGeometryRevision
                });
                if(result.SessionId!=fitSessionId || result.GeometryRevision!=fitGeometryRevision || result.Cancelled)
                {
                    imageCanvas.ClearFitPreview();
                    L.Set(status,"Text",L.Get("RFitCx"));
                    return;
                }
                imageCanvas.ClearFitPreview();
                if(result.Noop)
                {
                    L.Set(status,"Text",LiveFitStatus(result.Report,true));
                    return;
                }
                MergeRegions(document!.SourceRegions,result.Document.SourceRegions,layerId);
                document.OutputStale=true;
                inspectParts=false;regionToggle.IsChecked=true;
                MarkEdited(true);UpdatePreview();
                if(selected!=null)imageCanvas.SelectRegion(selected);
                L.Set(status,"Text",LiveFitStatus(result.Report,false));
            },allowEditing:true);
        }
        finally
        {
            worker.FitFrame-=OnFitFrame;fittingSession=false;fitSessionId=null;
            imageCanvas.ClearFitPreview();
        }
        UpdateCanvasRegions();RefreshInspector();
    }
    private void OnFitFrame(FitFrame frame)
    {
        lock(fitGate)
        {
            if(frame.SessionId!=fitSessionId || frame.GeometryRevision!=fitGeometryRevision)return;
            if(!frame.Keyframe && frame.Sequence<=fitLastSequence)return;
            foreach(var patch in frame.Regions)fitShadow[patch.Id]=patch.Contours;
            fitLastSequence=frame.Sequence;fitPending=frame;
            if(fitDispatchQueued)return;
            fitDispatchQueued=true;
        }
        Dispatcher.BeginInvoke(()=>
        {
            FitFrame? pending;Dictionary<string,List<BezierContour>> snapshot;
            lock(fitGate)
            {
                fitDispatchQueued=false;pending=fitPending;
                snapshot=fitShadow.ToDictionary(p=>p.Key,p=>p.Value);
            }
            if(pending==null || !fittingSession)return;
            imageCanvas.ApplyFitPreview(snapshot);
            if(pending.Summary!=null)
                L.Set(status,"Text",L.Format("RFitRn",pending.Summary.VerticesMoving,pending.Summary.SharedBoundaries));
        });
    }
    private void ResetFittedRegions(string layerId)
    {
        if(busy || document==null)return;
        bool changed=false;
        foreach(var region in document.SourceRegions.Where(r=>r.LayerId==layerId && !r.IsAlpha && !r.Deleted && r.UncollapsedContours.Count>0))
        {
            region.Contours=Json.Decode<List<BezierContour>>(Json.Encode(region.UncollapsedContours));
            region.TransferredSpans.Clear();region.HistoryRevision++;region.Edited=true;changed=true;
        }
        if(!changed)return;
        imageCanvas.RefreshSharedGeometry();MarkEdited(true);RefreshInspector();
        L.Set(status,"Text",L.Get("RFitBl"));
    }
    private void DetachSharedEdges(BezierRegion region)
    {
        if(document==null || busy || region.IsAlpha)return;
        var vertices=region.Contours.SelectMany(c=>c.Vertices).ToArray();
        var edges=vertices.Select(v=>v.SeamId).OfType<string>().ToHashSet();
        var nodes=vertices.Select(v=>v.JunctionId).OfType<string>().ToHashSet();
        foreach(var other in document.SourceRegions.Where(r=>r.LayerId==region.LayerId && !r.IsAlpha))
        {
            bool changed=false;
            foreach(var v in other.Contours.SelectMany(c=>c.Vertices))
            {
                if(v.SeamId!=null && edges.Contains(v.SeamId)){v.SeamId=null;v.SeamReverse=false;changed=true;}
            }
            // A triple junction can still join two neighbors after detaching
            // the third. Keep their node identity while any incident seam lives.
            foreach(var contour in other.Contours)
                for(int i=0;i<contour.Vertices.Count;i++)
                {
                    var v=contour.Vertices[i];var previous=contour.Vertices[(i+contour.Vertices.Count-1)%contour.Vertices.Count];
                    if(v.JunctionId!=null && nodes.Contains(v.JunctionId) && v.SeamId==null && previous.SeamId==null)
                    {v.JunctionId=null;changed=true;}
                }
            if(changed){other.HistoryRevision++;other.Edited=true;other.CollapseEvidenceOwnership=false;}
        }
        imageCanvas.RefreshSharedGeometry();MarkEdited(true);RefreshInspector();
    }
    private string CollapseResultText(string? layerId=null)
    {
        if(document==null)return "";
        var reports=document.SourceRegions.Where(r=>r.IsAlpha && !r.IsRejected && (layerId==null || r.LayerId==layerId)).Select(r=>r.CollapseReport).OfType<CollapseReport>().Where(r=>r.WasRun || r.Iterations>0).ToArray();
        return reports.Length==0?"":L.Concat(" · ",string.Join(" · ",reports.Select(FittingReportText)));
    }
    private static string LiveFitStatus(CollapseReport? report,bool noop)
    {
        if(report==null)return L.Get(noop?"RFitNv":"RFitSe");
        if(report.Issues.Any(i=>i.Kind is "blocked" or "ambiguous") || report.Unresolved>0 && report.ChangedRegions==0)
            return report.ChangedRegions==0?L.Get("RFitNv"):L.Format("RFitSt",report.Unresolved);
        if(report.ChangedRegions==0)return L.Get("RFitNv");
        return L.Format("RFitSe",report.ChangedRegions);
    }
    private readonly CheckBox collapseSharedSpaces=new(), liveFitAttractAlpha=new();
    private readonly TextBox liveFitSpeed=new(){Width=66}, liveFitJoinDistance=new(){Width=66}, liveFitSmoothness=new(){Width=66}, liveFitRuntimeLimit=new(){Width=66};
    private readonly TextBlock collapseValidation=new(){TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
    private bool refreshingCollapseSettings;
    private bool CollapseFieldsValid=>document==null || TryCollapseValues(out _,out _,out _,out _);
    private bool TryCollapseValues(out double speed,out double join,out double smoothness,out double runtime)
    {
        speed=join=smoothness=runtime=0;
        bool Number(string text,double min,double max,out double value)=>
            (double.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out value) || double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)) && double.IsFinite(value) && value>=min && value<=max;
        return Number(liveFitSpeed.Text,.05,8,out speed) && Number(liveFitJoinDistance.Text,0,16,out join)
            && Number(liveFitSmoothness.Text,0,1,out smoothness) && Number(liveFitRuntimeLimit.Text,0,120,out runtime);
    }
    private void BuildCollapseSettings(Panel panel)
    {
        panel.Children.Add(new Border{Height=1,Margin=new(0,4,0,10),Background=B("BorderBrush")});
        var heading=new DockPanel{Margin=new(0,0,0,7)};
        var help=HelpIcon(L.Get("ColHlp"));DockPanel.SetDock(help,Dock.Right);heading.Children.Add(help);
        L.Set(collapseSharedSpaces,"Content",L.Get("ColOn0"));Identify(collapseSharedSpaces,L.Get("ColOn0"));heading.Children.Add(collapseSharedSpaces);panel.Children.Add(heading);
        void Row(string id,Control field,string helpId)
        {
            var row=new DockPanel{Margin=new(0,0,0,7)};
            var icon=HelpIcon(L.Get(helpId));DockPanel.SetDock(icon,Dock.Right);row.Children.Add(icon);
            DockPanel.SetDock(field,Dock.Right);row.Children.Add(field);row.Children.Add(Text(L.Get(id),12,"MutedBrush"));Identify(field,L.Get(id));panel.Children.Add(row);
        }
        Row("ColSpd",liveFitSpeed,"ColSpH");Row("ColJin",liveFitJoinDistance,"ColJnH");Row("ColSmo",liveFitSmoothness,"ColSmH");Row("ColTim",liveFitRuntimeLimit,"ColTmH");
        L.Set(liveFitAttractAlpha,"Content",L.Get("ColAlp"));Identify(liveFitAttractAlpha,L.Get("ColAlp"));
        var alphaRow=new DockPanel{Margin=new(0,0,0,7)};var alphaHelp=HelpIcon(L.Get("ColAlH"));DockPanel.SetDock(alphaHelp,Dock.Right);alphaRow.Children.Add(alphaHelp);alphaRow.Children.Add(liveFitAttractAlpha);panel.Children.Add(alphaRow);
        collapseValidation.Foreground=B("WarningBrush");L.Set(collapseValidation,"Text",L.Get("ColErr"));panel.Children.Add(collapseValidation);
        collapseSharedSpaces.Click+=(_,_)=>EditCollapseSettings();liveFitAttractAlpha.Click+=(_,_)=>EditCollapseSettings();
        foreach(var field in new[]{liveFitSpeed,liveFitJoinDistance,liveFitSmoothness,liveFitRuntimeLimit})field.TextChanged+=(_,_)=>EditCollapseSettings();
    }
    private void RefreshCollapseSettings()
    {
        refreshingCollapseSettings=true;
        collapseSharedSpaces.IsChecked=document?.CollapseSharedSpaces??false;liveFitAttractAlpha.IsChecked=document?.LiveFitAttractAlpha??true;
        liveFitSpeed.Text=(document?.LiveFitSpeed??1).ToString(CultureInfo.CurrentCulture);
        liveFitJoinDistance.Text=(document?.LiveFitJoinDistance??2).ToString(CultureInfo.CurrentCulture);
        liveFitSmoothness.Text=(document?.LiveFitSmoothness??.5).ToString(CultureInfo.CurrentCulture);
        liveFitRuntimeLimit.Text=(document?.LiveFitRuntimeLimit??8).ToString(CultureInfo.CurrentCulture);
        refreshingCollapseSettings=false;UpdateCollapseSettingsState();
    }
    private void UpdateCollapseSettingsState()
    {
        collapseSharedSpaces.IsEnabled=!busy && document!=null;
        foreach(var field in new Control[]{liveFitAttractAlpha,liveFitSpeed,liveFitJoinDistance,liveFitSmoothness,liveFitRuntimeLimit})field.IsEnabled=!busy && document!=null;
        collapseValidation.Visibility=CollapseFieldsValid?Visibility.Collapsed:Visibility.Visible;
    }
    private void EditCollapseSettings()
    {
        if(refreshingCollapseSettings || busy || document==null)return;
        if(!TryCollapseValues(out var speed,out var join,out var smoothness,out var runtime))
        {
            UpdateCollapseSettingsState();UpdateControls();
            return;
        }
        var before=Json.Encode(CollapseOptions.From(document));
        document.CollapseSharedSpaces=collapseSharedSpaces.IsChecked==true;document.LiveFitAttractAlpha=liveFitAttractAlpha.IsChecked==true;
        document.LiveFitSpeed=speed;document.LiveFitJoinDistance=join;document.LiveFitSmoothness=smoothness;document.LiveFitRuntimeLimit=runtime;
        document.LiveFitVersion=4;UpdateCollapseSettingsState();
        if(before==Json.Encode(CollapseOptions.From(document)))return;
        MarkEdited(true);RefreshList();L.Set(status,"Text",L.Get("ColChg"));
    }
}
