using System.Windows;

namespace Cuttr.App;

public partial class MainWindow
{
    private bool regionWorkActive;
    private TimeSpan? regionEstimateDeadline;
    private readonly System.Windows.Controls.TextBlock regionWorkSummary = new()
    {
        Margin=new(16,8,12,8), Visibility=Visibility.Collapsed,
        TextTrimming=TextTrimming.CharacterEllipsis
    };
    private void ResetRegionProgress()
    {
        regionWorkActive=false;regionEstimateDeadline=null;
        regionWorkSummary.Visibility=Visibility.Collapsed;
    }
    private static string FormatDuration(TimeSpan value)
    {
        long hours=(long)value.TotalHours;
        return hours>0?$"{hours}:{value.Minutes:00}:{value.Seconds:00}":value.ToString(@"m\:ss");
    }
    private static TimeSpan? EstimateRemaining(TimeSpan elapsedTime,double? fraction)
    {
        if(fraction is null or <=0 or >1)return null;
        double seconds=elapsedTime.TotalSeconds*(1-fraction.Value)/fraction.Value;
        if(!double.IsFinite(seconds) || seconds>TimeSpan.MaxValue.TotalSeconds)return null;
        return TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0,seconds)));
    }
    private void UpdateElapsedTime()
    {
        string elapsedTime=FormatDuration(watch.Elapsed);
        if(fileProgress.IsVisible)L.Set(fileProgress.Timing,"Text",L.Concat(elapsedTime,L.Get("AgxW18")));
        if(regionWorkActive)
        {
            if(regionEstimateDeadline is {} deadline && deadline>watch.Elapsed)
                L.Set(elapsed,"Text",L.Format("EWQByY",elapsedTime,FormatDuration(TimeSpan.FromSeconds(Math.Ceiling((deadline-watch.Elapsed).TotalSeconds)))));
            else L.Set(elapsed,"Text",L.Format("RPrg03",elapsedTime));
        }
        else if(EstimateRemaining(watch.Elapsed,estimatedProgress) is{} remaining)
            L.Set(elapsed,"Text",L.Format("EWQByY",elapsedTime,FormatDuration(remaining)));
        else L.Set(elapsed,"Text",L.Concat(elapsedTime,L.Get("AgxW18")));
    }
    private void UpdateWorkerProgress(string message,int current,int total,int? completedLayers=null,int? totalLayers=null,RegionWorkProgress? regionWork=null)
    {
        if(!busy)return;
        if(fileProgress.IsVisible && fileProgress.Cancel.IsEnabled)
            fileProgress.Report(message,completedLayers??current,totalLayers??total);
        if(regionWork is {} work)
        {
            regionWorkActive=true;estimatedProgress=null;
            regionEstimateDeadline=work.RemainingSeconds is >0 and var seconds && double.IsFinite(seconds) && seconds<TimeSpan.MaxValue.TotalSeconds-watch.Elapsed.TotalSeconds
                ?watch.Elapsed+TimeSpan.FromSeconds(seconds):null;
            UpdateElapsedTime();
            L.Set(status,"Text",total>0?L.Concat(message,$" · {Math.Clamp(current,0,total)}/{total}"):message);
            // Results still need to be decoded and applied to the live document.
            double overall=Math.Clamp(work.Fraction,0,.99);
            progress.IsIndeterminate=false;progress.Value=overall;
            progressCount.Visibility=Visibility.Visible;
            L.Set(progressCount,"Text",L.Format("RPrg01",Math.Clamp(work.Completed,0,work.Total),work.Total,(int)(overall*100)));
            regionWorkSummary.Visibility=Visibility.Visible;
            L.Set(regionWorkSummary,"Text",L.Format("RPrg02",work.Layers,work.Prompts,work.Prompts-work.NewMasks,work.NewMasks));
            return;
        }
        ResetRegionProgress();
        // Overall counts refer to exported Photoshop cuts. While discovering
        // cuts, show the completed count without inventing a final denominator.
        bool layers=completedLayers.HasValue && totalLayers.HasValue;
        int count=layers?completedLayers!.Value:current;
        int maximum=layers?totalLayers!.Value:total;
        double fraction=maximum>0?Math.Clamp((double)count/maximum,0,1):0;
        estimatedProgress=maximum>0 && fraction>0?fraction:null;
        UpdateElapsedTime();
        L.Set(status,"Text",layers && total>0?L.Concat(message,$" · {Math.Clamp(current,0,total)}/{total}"):message);
        progress.IsIndeterminate=maximum<=0;
        progress.Value=fraction;
        progressCount.Visibility=maximum>0 || layers?Visibility.Visible:Visibility.Collapsed;
        if(layers && maximum<=0)L.Set(progressCount,"Text",L.Format("ACut05",Math.Max(0,count)));
        if(maximum>0)
            L.Set(progressCount,"Text",layers
                ?L.Format("ACut01",Math.Clamp(count,0,maximum),maximum,(int)(fraction*100))
                :$"{(int)(fraction*100)}% · {Math.Clamp(count,0,maximum)}/{maximum}");
    }
}
