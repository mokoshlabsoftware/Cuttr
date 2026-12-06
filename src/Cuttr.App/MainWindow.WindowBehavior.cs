using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shell;

namespace Cuttr.App;

public partial class MainWindow
{
    private FrameworkElement? windowDragBar;
    private bool closeConfirmationPending;
    private IntPtr windowHandle;
    private bool windowBoundsCheckPending;
    private Button minimizeWindowButton = null!, maximizeWindowButton = null!, closeWindowButton = null!;
    private const int WmNcHitTest=0x0084;
    private const int WmDisplayChange=0x007e;
    private const int WmDpiChanged=0x02e0;
    private const int HtCaption=2;

    private FrameworkElement BuildWindowControls()
    {
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button CaptionButton(string name, string glyph, Action action)
        {
            var button = Button(name, action);
            L.Set(button, "Content", Controls.SheetIcon.For(glyph=="\uE921"?"minus":glyph=="\uE922"?"maximize":"close",13));
            button.Width = 44; button.Height = 32; button.Padding = new(0); button.Margin = new(0); button.BorderThickness = new(0);
            button.Background = B("PanelBrush");
            controls.Children.Add(button);
            return button;
        }
        minimizeWindowButton = CaptionButton(L.Get("EomCZQ"), "\uE921", () => SystemCommands.MinimizeWindow(this));
        maximizeWindowButton = CaptionButton(L.Get("BLFFml"), "\uE922", () =>
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        });
        closeWindowButton = CaptionButton(L.Get("CRLi3E"), "\uE8BB", () => SystemCommands.CloseWindow(this));
        StateChanged += (_, _) =>
        {
            UpdateWindowControls();
            if(WindowState==WindowState.Normal)ScheduleWindowBoundsCheck();
        };
        UpdateWindowControls();
        return controls;
    }

    private void UpdateWindowControls()
    {
        bool maximized = WindowState == WindowState.Maximized;
        ((Controls.SheetIcon)maximizeWindowButton.Content).Kind=maximized?"restore":"maximize";
        var name = maximized ? L.Get("DHxXJA") : L.Get("BLFFml");
        L.Set(maximizeWindowButton, "ToolTip", name);
        Identify(maximizeWindowButton, name);
    }

    private void InitializeWindowDragging()
    {
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        // Let Windows handle moving, snapping, double-click and dragging a
        // maximized window back to its restored size. No manual mouse capture.
        SourceInitialized+=(_,_)=>
        {
            if(PresentationSource.FromVisual(this) is HwndSource source)
            {
                windowHandle=source.Handle;
                source.AddHook(WindowMessageHook);
                EnsureWindowFitsWorkArea(source.Handle);
            }
        };
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size;public NativeRect Monitor,Work;public uint Flags; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,int x,int y,int width,int height,uint flags);

    private void EnsureWindowFitsWorkArea(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero || WindowState!=WindowState.Normal)return;
        var info=new MonitorInfo{Size=System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info))return;
        var dpi=VisualTreeHelper.GetDpi(this);
        FitInitialWindowSize((info.Work.Right-info.Work.Left)/dpi.DpiScaleX,
            (info.Work.Bottom-info.Work.Top)/dpi.DpiScaleY);
        if(!GetWindowRect(hwnd,out var current))return;
        var fitted=FitWindowBoundsToWorkArea(current,info.Work);
        if(fitted.Left==current.Left && fitted.Top==current.Top && fitted.Right==current.Right && fitted.Bottom==current.Bottom)return;
        SetWindowPos(hwnd,IntPtr.Zero,fitted.Left,fitted.Top,fitted.Right-fitted.Left,fitted.Bottom-fitted.Top,0x0014); // NOACTIVATE | NOZORDER
    }

    private void FitInitialWindowSize(double width,double height)
    {
        // A 920-DIP default extends below a 1080p screen at 125% scaling,
        // hiding progress and Cancel. Allow smaller work areas as well.
        MinWidth=Math.Min(MinWidth,width);MinHeight=Math.Min(MinHeight,height);
        Width=Math.Min(Width,width);Height=Math.Min(Height,height);
    }

    private static NativeRect FitWindowBoundsToWorkArea(NativeRect window,NativeRect work)
    {
        var workWidth=Math.Max(1,work.Right-work.Left);
        var workHeight=Math.Max(1,work.Bottom-work.Top);
        var width=Math.Clamp(window.Right-window.Left,1,workWidth);
        var height=Math.Clamp(window.Bottom-window.Top,1,workHeight);
        var left=Math.Clamp(window.Left,work.Left,work.Right-width);
        var top=Math.Clamp(window.Top,work.Top,work.Bottom-height);
        return new NativeRect{Left=left,Top=top,Right=left+width,Bottom=top+height};
    }

    private void ScheduleWindowBoundsCheck()
    {
        if(windowHandle==IntPtr.Zero || windowBoundsCheckPending)return;
        windowBoundsCheckPending=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(() =>
        {
            windowBoundsCheckPending=false;
            EnsureWindowFitsWorkArea(windowHandle);
        }));
    }

    private IntPtr WindowMessageHook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message is WmDisplayChange or WmDpiChanged)ScheduleWindowBoundsCheck();
        if(message!=WmNcHitTest || !IsLoaded || windowDragBar==null)return IntPtr.Zero;
        long coordinates=lParam.ToInt64();
        var screen=new Point(unchecked((short)(coordinates & 0xffff)),unchecked((short)((coordinates>>16)&0xffff)));
        var local=PointFromScreen(screen);
        if(!IsWindowCaptionPoint(local))return IntPtr.Zero;
        handled=true;
        return new IntPtr(HtCaption);
    }

    internal bool IsWindowCaptionPoint(Point point)
    {
        if(windowDragBar==null)return false;
        if(WindowState!=WindowState.Maximized && (point.X<6 || point.Y<6 || point.X>=ActualWidth-6))return false;
        var origin=windowDragBar.TranslatePoint(new Point(),this);
        if(!new Rect(origin,windowDragBar.RenderSize).Contains(point))return false;
        return IsWindowCaptionTarget(VisualTreeHelper.HitTest(this,point)?.VisualHit);
    }

    internal static bool IsWindowCaptionTarget(DependencyObject? target)
    {
        while(target!=null)
        {
            if(target is ButtonBase or TextBoxBase or PasswordBox or Selector or RangeBase or Thumb or MenuItem or Hyperlink)return false;
            target=target is Visual or Visual3D?VisualTreeHelper.GetParent(target):target is ContentElement content?ContentOperations.GetParent(content):LogicalTreeHelper.GetParent(target);
        }
        return true;
    }

    private void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(closingApproved)return;
        if(busy){e.Cancel=true;L.Set(status, "Text", L.Get("BBOL6X"));return;}
        if(!dirty)return;
        e.Cancel=true;
        if(closeConfirmationPending)return;
        closeConfirmationPending=true;
        // Closing must finish before showing a save prompt and attempting a
        // second Close. CanReplace can complete synchronously after "Don't save".
        Dispatcher.BeginInvoke(new Action(async ()=>
        {
            try
            {
                if(await CanReplace()){closingApproved=true;Close();}
            }
            finally {closeConfirmationPending=false;}
        }));
    }
}
