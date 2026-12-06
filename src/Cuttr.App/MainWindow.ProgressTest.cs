using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App;

public partial class MainWindow
{
    public async Task RunOutputProgressTest()
    {
        var directory=Path.Combine(App.Artifacts, "output-progress-test");Directory.CreateDirectory(directory);
        var checks=new List<string>();
        void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);checks.Add(message);}
        try
        {
            await RunBusy("Preparing output layers",async _=>
            {
                UpdateWorkerProgress("Fitting part boundaries / schoolUniform / arms",2,7,1,5);
                Check(progressCount.Visibility==Visibility.Visible && L.InvariantText(progressCount.Text)=="20% · 1/5 output layers completed" && progress.Value==.2 && !progress.IsIndeterminate,"Output layer percentage is separate from stage counts");
                Check(L.InvariantText(elapsed.Text).Contains("estimated left") && EstimateRemaining(TimeSpan.FromSeconds(30),.25)==TimeSpan.FromSeconds(90),"Remaining time is estimated from elapsed time and current overall progress");
                UpdateWorkerProgress("Fitting alpha boundary / next source",0,0,1,5);
                Check(progress.Value==.2 && !progress.IsIndeterminate,"Unknown stage duration preserves overall progress");
                UpdateWorkerProgress("Importing source",1,4);
                Check(progress.Value==.25 && progressCount.Text.Contains("25%"),"Other operations show their own percentage");
                UpdateWorkerProgress("Preparing output layers",0,0,0,0);
                Check(progress.IsIndeterminate && L.InvariantText(progressCount.Text)=="0 output layers completed","Undiscovered total shows completed output cuts without a false percentage");
                UpdateWorkerProgress("Fitting part boundaries / schoolUniform / arms",2,7,2,5);
                Width=1080;await System.Windows.Threading.Dispatcher.Yield();UpdateLayout();
                Check(progressCount.ActualWidth>0 && progressCount.TranslatePoint(new Point(),this).X+progressCount.ActualWidth<ActualWidth,"Layer counts remain visible at minimum window width");
                var bitmap=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(this);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(directory,"progress.png"));encoder.Save(file);
            });
            Check(progressCount.Visibility==Visibility.Collapsed && progress.Value==0 && !L.InvariantText(elapsed.Text).Contains("estimated left"),"Completion clears counters and leaves the final elapsed time");
            await RunBusy("Recalculating all regions",async _=>
            {
                var work=new RegionWorkProgress{Completed=8,Total=30,Fraction=8.0/30,Layers=3,Prompts=10,NewMasks=2};
                UpdateWorkerProgress("Fitting source regions / coat / sleeve",1,2,regionWork:work);
                Check(!progress.IsIndeterminate && progress.Value==8.0/30 && L.InvariantText(progressCount.Text)=="26% · 8/30 steps complete","Region progress uses the complete plan instead of the local stage fraction");
                Check(L.InvariantText(regionWorkSummary.Text)=="3 layers · 10 prompts · 8 reusable results · 2 masks to generate" && L.InvariantText(elapsed.Text).Contains("estimating"),"Inventory is visible and ETA stays unknown until measured");
                UpdateWorkerProgress("Fitting alpha boundary / next layer",0,0,regionWork:work);
                Check(progress.Value==8.0/30 && !progress.IsIndeterminate,"Unknown stage counts do not reset region progress");
                work.RemainingSeconds=90;
                UpdateWorkerProgress("Fitting part boundaries / coat / sleeve",1,5,regionWork:work);
                Check(L.InvariantText(elapsed.Text).Contains("estimated left"),"Region ETA uses the worker's measured remaining workload");
                regionEstimateDeadline=watch.Elapsed-TimeSpan.FromSeconds(1);UpdateElapsedTime();
                Check(L.InvariantText(elapsed.Text).Contains("estimating") && !L.InvariantText(elapsed.Text).Contains("estimated left"),"An overdue region estimate returns to estimating instead of zero");
                work.RemainingSeconds=90;
                UpdateWorkerProgress("Fitting part boundaries / coat / sleeve",1,5,regionWork:work);
                await System.Windows.Threading.Dispatcher.Yield();UpdateLayout();
                Check(regionWorkSummary.ActualWidth>0 && progressCount.TranslatePoint(new Point(),this).X+progressCount.ActualWidth<ActualWidth,"Region inventory and counters fit at minimum window width");
                var bitmap=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(this);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using(var file=File.Create(Path.Combine(directory,"region-progress.png")))encoder.Save(file);
                work.Completed=work.Total;work.Fraction=1;work.RemainingSeconds=0;
                UpdateWorkerProgress("Applying updated regions…",0,0,regionWork:work);
                Check(progress.Value<1,"Worker completion reserves final progress for applying results");
            });
            Check(regionWorkSummary.Visibility==Visibility.Collapsed && !regionWorkActive && regionEstimateDeadline==null,"Region completion clears the workload and its ETA");
            var cancelledWork=new RegionWorkProgress{Total=10,Layers=2,Prompts=2};
            await RunBusy("Cancel progress test",_=>{UpdateWorkerProgress("Working",0,1,regionWork:cancelledWork);throw new OperationCanceledException();});
            UpdateWorkerProgress("Late progress",1,2,regionWork:cancelledWork);
            Check(progressCount.Visibility==Visibility.Collapsed && regionWorkSummary.Visibility==Visibility.Collapsed && !regionWorkActive && !busy,"Cancellation and late events leave counters hidden");
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
