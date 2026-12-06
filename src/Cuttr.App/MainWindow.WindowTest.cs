using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Cuttr.App;

public partial class MainWindow
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);

    public async Task RunWindowTest()
    {
        var directory=Path.Combine(App.Artifacts, "window-test");Directory.CreateDirectory(directory);
        File.Delete(Path.Combine(directory,"report.json"));var checks=new List<string>();
        void Check(bool condition,string label){if(!condition)throw new InvalidOperationException(label);checks.Add(label);File.WriteAllLines(Path.Combine(directory,"steps.log"),checks);}
        Point CenterOf(FrameworkElement control)=>control.TranslatePoint(new Point(control.ActualWidth/2,control.ActualHeight/2),this);
        int NativeHit(Point point)
        {
            var screen=PointToScreen(point);
            var packed=unchecked((int)(ushort)(short)Math.Round(screen.X) | ((int)(ushort)(short)Math.Round(screen.Y)<<16));
            return SendMessage(new WindowInteropHelper(Shell).Handle,EditorWindow.WmNcHitTest,IntPtr.Zero,new IntPtr(packed)).ToInt32();
        }
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Render);UpdateLayout();
            var mainHandle=new WindowInteropHelper(Shell).Handle;
            var mainMonitorInfo=new EditorWindow.MonitorInfo{Size=Marshal.SizeOf<EditorWindow.MonitorInfo>()};
            Check(EditorWindow.GetWindowRect(mainHandle,out var displayedBounds) &&
                EditorWindow.GetMonitorInfo(EditorWindow.MonitorFromWindow(mainHandle,2),ref mainMonitorInfo) &&
                displayedBounds.Left>=mainMonitorInfo.Work.Left && displayedBounds.Top>=mainMonitorInfo.Work.Top &&
                displayedBounds.Right<=mainMonitorInfo.Work.Right && displayedBounds.Bottom<=mainMonitorInfo.Work.Bottom,
                "The displayed startup window is fully inside its monitor work area");
            var initialSize=(Shell.Width,Shell.Height,Shell.MinWidth,Shell.MinHeight);
            Shell.FitInitialWindowSize(1100,680);UpdateLayout();
            Check(Shell.Width<=1100 && Shell.Height<=680 && Shell.MinHeight<=680,"Initial window fits a small scaled work area instead of hiding the status bar");
            (Shell.Width,Shell.Height,Shell.MinWidth,Shell.MinHeight)=initialSize;UpdateLayout();
            var workArea=new EditorWindow.NativeRect{Left=0,Top=0,Right=1920,Bottom=1040};
            var aboveScreen=EditorWindow.FitWindowBoundsToWorkArea(new EditorWindow.NativeRect{Left=73,Top=-55,Right=1848,Bottom=985},workArea);
            Check(aboveScreen.Left==73 && aboveScreen.Top==0 && aboveScreen.Right==1848 && aboveScreen.Bottom==1040,
                "Startup bounds are moved down when centering leaves the title bar above the screen");
            var offScreen=EditorWindow.FitWindowBoundsToWorkArea(new EditorWindow.NativeRect{Left=2500,Top=1300,Right=3900,Bottom=2200},workArea);
            Check(offScreen.Left==520 && offScreen.Top==140 && offScreen.Right==1920 && offScreen.Bottom==1040,
                "Bounds from a disconnected display are clamped onto the nearest current work area");
            var oversized=EditorWindow.FitWindowBoundsToWorkArea(new EditorWindow.NativeRect{Left=-500,Top=-300,Right=3000,Bottom=1600},workArea);
            Check(oversized.Left==0 && oversized.Top==0 && oversized.Right==1920 && oversized.Bottom==1040,
                "A window larger than its monitor is reduced to the full work area");
            var leftMonitor=new EditorWindow.NativeRect{Left=-1920,Top=0,Right=0,Bottom=1040};
            var negativeCoordinates=EditorWindow.FitWindowBoundsToWorkArea(new EditorWindow.NativeRect{Left=-1800,Top=-40,Right=-400,Bottom=880},leftMonitor);
            Check(negativeCoordinates.Left==-1800 && negativeCoordinates.Top==0 && negativeCoordinates.Right==-400 && negativeCoordinates.Bottom==920,
                "Negative coordinates on a left-hand monitor remain on that monitor while the title bar is recovered");
            var idleModes=modeButtons.ToDictionary(pair=>pair.Key,pair=>pair.Value.IsEnabled);
            bool ModesRestored()=>idleModes.All(pair=>modeButtons[pair.Key].IsEnabled==pair.Value);
            await RunBusy("Testing cancellable operation",async token=>
            {
                UpdateLayout();
                var cancelPoint=toolbarCancelButton.TranslatePoint(new Point(),this);
                Check(toolbarCancelButton.IsVisible && toolbarCancelButton.IsEnabled &&
                    cancelPoint.X>=0 && cancelPoint.X+toolbarCancelButton.ActualWidth<=ActualWidth && cancelPoint.Y<100,
                    "Busy work always exposes a Cancel button at the top of the window");
                var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var release=new ManualResetEventSlim();
                using var registration=token.Register(()=>{entered.TrySetResult();release.Wait(TimeSpan.FromSeconds(2));});
                var clickWatch=System.Diagnostics.Stopwatch.StartNew();
                toolbarCancelButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                try
                {
                    Check(clickWatch.ElapsedMilliseconds<500,"Cancel returns promptly even when worker shutdown blocks");
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    await Dispatcher.Yield(DispatcherPriority.Input);
                    Check(token.IsCancellationRequested && !toolbarCancelButton.IsEnabled,"Dispatcher remains responsive while cancellation callbacks run");
                }
                finally {release.Set();}
                token.ThrowIfCancellationRequested();
            });
            Check(!busy && cancellation==null && !toolbarCancelButton.IsVisible && ModesRestored(),
                "Cancellation restores editing and clears busy state");
            try {await RunBusy("Testing failed operation",_=>throw new InvalidOperationException("Expected responsiveness test failure"));}
            catch(InvalidOperationException error) when(error.Message=="Expected responsiveness test failure") { }
            Check(!busy && cancellation==null && !toolbarCancelButton.IsVisible && ModesRestored(),
                "Failed operations restore controls before error handling");
            var ping=await worker.Send<System.Text.Json.JsonElement>("ping");
            Check(ping.GetProperty("status").GetString()=="ready","Worker protocol still decodes replies after background parsing change");
            var empty=CenterOf(documentLabel);
            Check(IsWindowCaptionPoint(empty),"Empty toolbar space is a drag surface");
            Check(NativeHit(empty)==EditorWindow.HtCaption,"Real native hit-testing returns caption for the toolbar");
            var inspectorTop=inspectorTabs.TranslatePoint(new Point(),this);
            Check(Math.Abs(inspectorTop.Y-156)<1,"Inspector starts below the title, action, and canvas-control bars");
            Check(NativeHit(new Point(32,16))==EditorWindow.HtCaption,"The logo is part of the native window drag area");
            Check(NativeHit(new Point(400,3))!=EditorWindow.HtCaption,"Top window edge remains available for resizing");
            Check(mainMenu.Items.OfType<MenuItem>().All(item=>NativeHit(CenterOf(item))!=EditorWindow.HtCaption),"Top menus retain normal mouse input");
            Check(NativeHit(CenterOf(saveButton))!=EditorWindow.HtCaption && NativeHit(CenterOf(exportButton))!=EditorWindow.HtCaption,"Disabled toolbar buttons never become caption regions");
            exportButton.IsEnabled=true;saveButton.IsEnabled=true;
            Check(NativeHit(CenterOf(exportButton))!=EditorWindow.HtCaption && NativeHit(CenterOf(saveButton))!=EditorWindow.HtCaption,"Enabled toolbar buttons retain normal mouse input");
            Check(!IsWindowCaptionPoint(CenterOf(modeButtons["Nodes"])),"Mode tabs remain interactive rather than draggable caption");
            Check(!IsWindowCaptionPoint(new Point(500,300)),"Image and node work areas are not window drag regions");
            Shell.WindowState=WindowState.Maximized;await Task.Delay(100);UpdateLayout();
            Check(NativeHit(CenterOf(documentLabel))==EditorWindow.HtCaption,"Maximized window toolbar still uses native caption behavior");
            Shell.WindowState=WindowState.Normal;await Task.Delay(100);UpdateLayout();
            Check(NativeHit(CenterOf(documentLabel))==EditorWindow.HtCaption,"Restored window retains its toolbar drag region");
            Check(!IsMouseCaptured,"Caption hit-testing does not retain WPF mouse capture");
            Check(new[] { minimizeWindowButton, maximizeWindowButton, closeWindowButton }.All(b => b.IsVisible && b.IsEnabled && NativeHit(CenterOf(b)) != EditorWindow.HtCaption), "All three window buttons are visible, enabled, and excluded from dragging");
            maximizeWindowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(100); UpdateLayout();
            Check(Shell.WindowState == WindowState.Maximized && (string)maximizeWindowButton.ToolTip == "Restore window", "Maximize button maximizes the window and becomes Restore");
            maximizeWindowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(100); UpdateLayout();
            Check(Shell.WindowState == WindowState.Normal && (string)maximizeWindowButton.ToolTip == "Maximize window", "Restore button returns the window to its normal size");
            minimizeWindowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(100);
            Check(Shell.WindowState == WindowState.Minimized, "Minimize button minimizes the window");
            SystemCommands.RestoreWindow(Shell); await Task.Delay(100); UpdateLayout();
            var originalWidth = Shell.Width; Shell.Width = Shell.MinWidth; UpdateLayout();
            Check(new[] { minimizeWindowButton, maximizeWindowButton, closeWindowButton, exportButton }.All(b =>
            {
                var p = b.TranslatePoint(new Point(), this);
                return p.X >= 0 && p.X + b.ActualWidth <= ActualWidth;
            }), "Window and export buttons remain inside the toolbar at minimum width");
            Shell.Width = originalWidth; UpdateLayout();
            var secondary=new EditorWindow{WindowStartupLocation=WindowStartupLocation.Manual,Left=Shell.Left+40,Top=Shell.Top+40};
            var closed=new TaskCompletionSource();int closedCount=0;
            secondary.Closed+=(_,_)=>{closedCount++;closed.SetResult();};secondary.Show();
            // Dirty with no document makes CanReplace finish synchronously, the
            // same timing as choosing Don't save. No modal dialog is needed.
            secondary.Active!.dirty=true;secondary.Close();
            Check(!closed.Task.IsCompleted && secondary.ConfirmingClose,"Dirty close defers confirmation until Closing returns");
            secondary.Close();
            Check(await Task.WhenAny(closed.Task,Task.Delay(2000))==closed.Task && closedCount==1,"Repeated close requests complete once without reentrant Close errors");
            var closeTarget = new EditorWindow(); var buttonClosed = new TaskCompletionSource();
            closeTarget.Closed += (_, _) => buttonClosed.SetResult(); closeTarget.Show();
            closeTarget.Active!.closeWindowButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(await Task.WhenAny(buttonClosed.Task, Task.Delay(2000)) == buttonClosed.Task, "Close button closes the window through the normal closing handler");
            var surface = (FrameworkElement)Content; surface.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(directory, "window-controls.png"))) encoder.Save(stream);
            File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="passed",checks}));
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"report.json"),Json.Encode(new{status="failed",checks,error=error.ToString()}));}
        finally{dirty=false;closingApproved=true;Close();}
    }
}
