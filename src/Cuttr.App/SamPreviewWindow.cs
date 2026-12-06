using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Cuttr.App.Controls;

namespace Cuttr.App;

internal sealed class SamPreviewWindow : Window
{
    private readonly WorkerClient service;
    private readonly Document document;
    private readonly ComboBox layerPicker=new(){MinWidth=120,DisplayMemberPath="Name"};
    private readonly TextBox prompt=new(){MinWidth=140,VerticalContentAlignment=VerticalAlignment.Center};
    private readonly Button run=new(){Content="Preview mask"};
    private readonly TextBlock message=new(){Margin=new(6)};
    private readonly Canvas stage=new(){Background=Brushes.DimGray,ClipToBounds=true};
    private readonly Image artwork=new(){Stretch=Stretch.Fill},overlay=new(){Stretch=Stretch.Fill,IsHitTestVisible=false};
    private readonly Rectangle selection=new(){Stroke=Brushes.White,StrokeThickness=2,IsHitTestVisible=false,StrokeDashArray=new(){4,2}};
    private Point? start;
    private Rect roi;
    private CancellationTokenSource? active;
    private bool closed;
    internal SamPreviewWindow(Document doc,string? selected,WorkerClient main)
    {
        document=doc;service=new(main.DirectoryPath);Title="SAM 3 preview";Width=780;Height=610;
        LicenseWindowParts.ApplyTheme(this);
        var root=new DockPanel{Margin=new(8)};Content=root;
        var tools=new DockPanel{Margin=new(0,0,0,6)};DockPanel.SetDock(tools,Dock.Top);root.Children.Add(tools);
        tools.Children.Add(layerPicker);DockPanel.SetDock(run,Dock.Right);tools.Children.Add(run);
        tools.Children.Add(prompt);prompt.ToolTip="Describe the region to find";System.Windows.Automation.AutomationProperties.SetName(prompt,"Mask prompt");
        DockPanel.SetDock(message,Dock.Bottom);root.Children.Add(message);
        var view=new Viewbox{Stretch=Stretch.Uniform,Child=stage};root.Children.Add(view);
        stage.Children.Add(artwork);stage.Children.Add(overlay);stage.Children.Add(selection);
        stage.ToolTip="Drag to select a search rectangle. Double-click to use the whole layer.";
        layerPicker.ItemsSource=doc.Layers.Where(l=>l.Kind!="group" && l.HasPixels).ToList();
        layerPicker.SelectionChanged+=async (_,_)=>await LoadLayer();
        layerPicker.SelectedItem=doc.Layers.Find(l=>l.Id==selected);
        if(layerPicker.SelectedIndex<0)layerPicker.SelectedIndex=0;
        stage.MouseLeftButtonDown+=(_,e)=>
        {
            if(layerPicker.SelectedItem is not SourceLayer l)return;
            InvalidateMask();if(e.ClickCount==2){SetRoi(new(0,0,l.Width,l.Height));return;}
            start=e.GetPosition(stage);stage.CaptureMouse();e.Handled=true;
        };
        stage.MouseMove+=(_,e)=>{if(start is {} p)SetRoi(new Rect(p,Clamp(e.GetPosition(stage))));};
        stage.MouseLeftButtonUp+=(_,e)=>
        {
            if(start is not {} p)return;
            var selectedRect=new Rect(p,Clamp(e.GetPosition(stage)));start=null;stage.ReleaseMouseCapture();
            if(selectedRect.Width>=1 && selectedRect.Height>=1)SetRoi(selectedRect);
            else SetRoi(new(0,0,stage.Width,stage.Height));
        };
        run.Click+=async (_,_)=>await Preview();
        prompt.TextChanged+=(_,_)=>{InvalidateMask();run.IsEnabled=prompt.Text.Trim().Length>0;};
        prompt.KeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Preview();}};
        run.IsEnabled=false;
        Closed+=(_,_)=>{closed=true;InvalidateMask();service.Dispose();};
    }
    private void InvalidateMask(){if(active!=null){_=active.CancelAsync();active=null;}overlay.Source=null;message.Text="";}
    private Point Clamp(Point p)=>new(Math.Clamp(p.X,0,stage.Width),Math.Clamp(p.Y,0,stage.Height));
    private void SetRoi(Rect r){roi=r;Canvas.SetLeft(selection,r.X);Canvas.SetTop(selection,r.Y);selection.Width=r.Width;selection.Height=r.Height;}
    private async Task LoadLayer()
    {
        InvalidateMask();artwork.Source=null;if(layerPicker.SelectedItem is not SourceLayer l)return;
        stage.Width=artwork.Width=l.Width;stage.Height=artwork.Height=l.Height;SetRoi(new(0,0,l.Width,l.Height));
        try{var img=await ImageAssetCache.GetAsync(service.Asset(l.Image),Math.Min(l.Width,1200));if(!closed && layerPicker.SelectedItem==l)artwork.Source=img;}
        catch(Exception ex){if(!closed)message.Text=ex.Message;}
    }
    private sealed record Result(string? Image,double Confidence);
    private async Task Preview()
    {
        if(layerPicker.SelectedItem is not SourceLayer l || prompt.Text.Trim().Length==0 || roi.Width<1 || roi.Height<1)return;
        InvalidateMask();var cancel=active=new();
        int x=(int)Math.Floor(roi.Left),y=(int)Math.Floor(roi.Top),w=(int)Math.Ceiling(roi.Right)-x,h=(int)Math.Ceiling(roi.Bottom)-y;
        message.Text="Finding mask…";
        try
        {
            var result=await service.Send<Result>("sam_crop_preview",options:new{image=l.Image,layerName=l.Name,x,y,w,h,
                prompt=prompt.Text.Trim(),resolution=document.SamResolution,threshold=document.Threshold},token:cancel.Token,reportProgress:false);
            if(active!=cancel)return;
            if(result.Image==null){message.Text="No matching mask";return;}
            var mask=await ImageAssetCache.GetAsync(service.Asset(result.Image),Math.Min(1200,w));
            if(active!=cancel)return;
            overlay.Width=w;overlay.Height=h;Canvas.SetLeft(overlay,x);Canvas.SetTop(overlay,y);overlay.Source=mask;
            message.Text=$"Confidence {result.Confidence:P0} · {w} × {h} px";
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(active==cancel)message.Text=ex.Message;}
        finally{if(active==cancel)active=null;}
    }
}
