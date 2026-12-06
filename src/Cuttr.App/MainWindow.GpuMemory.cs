using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    private readonly TextBlock gpuMemoryLabel=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,12,0),FontSize=12};
    private readonly DispatcherTimer gpuMemoryTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    private readonly CancellationTokenSource gpuMemoryCancellation=new();
    private bool gpuMemoryPolling,gpuMemoryClosed,gpuMemoryUnavailable;
    internal Func<CancellationToken,Task<IReadOnlyList<GpuMemoryReading>>> GpuMemoryRequest=GpuMemoryReader.ReadAsync;

    private void InitializeGpuMemory(DockPanel statusLine)
    {
        DockPanel.SetDock(gpuMemoryLabel,Dock.Right);statusLine.Children.Add(gpuMemoryLabel);
        gpuMemoryLabel.Foreground=B("MutedBrush");L.Set(gpuMemoryLabel,"Text",L.Get("VRAM01"));
        Identify(gpuMemoryLabel,L.Get("VRAM02"));
        gpuMemoryTimer.Tick+=async(_,_)=>await RefreshGpuMemory();
        IsVisibleChanged+=async(_,_)=>{
            if(!IsVisible || App.IsTestRun || gpuMemoryClosed){gpuMemoryTimer.Stop();return;}
            gpuMemoryTimer.Start();await RefreshGpuMemory();
        };
        Closed+=(_,_)=>StopGpuMemory();
    }

    private void StopGpuMemory()
    {
        if(gpuMemoryClosed)return;
        gpuMemoryClosed=true;gpuMemoryTimer.Stop();gpuMemoryCancellation.Cancel();
        if(!gpuMemoryPolling)gpuMemoryCancellation.Dispose();
    }

    private async Task RefreshGpuMemory()
    {
        if(gpuMemoryClosed || gpuMemoryPolling)return;
        gpuMemoryPolling=true;
        try
        {
            var readings=await GpuMemoryRequest(gpuMemoryCancellation.Token);
            if(gpuMemoryClosed)return;
            if(readings.Count==0){ShowGpuMemoryUnavailable();return;}
            gpuMemoryUnavailable=false;
            // Never add VRAM across adapters: it is not one shared memory pool.
            var first=readings[0];
            L.Set(gpuMemoryLabel,"Text",L.Concat(readings.Count>1?"GPU "+first.Index+" · ":"",L.Format("VRAM03",first.FreeMiB/1024,first.TotalMiB/1024)));
            gpuMemoryLabel.Foreground=B(first.Low?"WarningBrush":"MutedBrush");
            var lines=readings.Select(r=>L.Concat("GPU ",r.Index," · ",r.Name,"\n",L.Format("VRAM03",r.FreeMiB/1024,r.TotalMiB/1024),"\n")).ToArray();
            L.Set(gpuMemoryLabel,"ToolTip",L.Concat(L.Concat(lines),"\n",L.Get("VRAM04")));
            L.Set(gpuMemoryLabel,"AutomationHelp",L.Read(gpuMemoryLabel,"ToolTip"));
        }
        catch(OperationCanceledException)when(gpuMemoryClosed){}
        catch(Exception error)
        {
            if(!gpuMemoryClosed)
            {
                if(!gpuMemoryUnavailable)AppLog.Write("GPU monitor",error.Message);
                ShowGpuMemoryUnavailable();
            }
        }
        finally{gpuMemoryPolling=false;if(gpuMemoryClosed)gpuMemoryCancellation.Dispose();}
    }

    private void ShowGpuMemoryUnavailable()
    {
        gpuMemoryUnavailable=true;gpuMemoryLabel.Foreground=B("MutedBrush");
        L.Set(gpuMemoryLabel,"Text",L.Get("VRAM05"));L.Set(gpuMemoryLabel,"ToolTip",L.Get("VRAM06"));
        L.Set(gpuMemoryLabel,"AutomationHelp",L.Get("VRAM06"));
    }
}
