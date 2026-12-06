using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TracerLab.Imaging.Brushes;
using TracerLab.Imaging.Regions;

namespace Cuttr.App;

public partial class MainWindow
{
    private enum PaintTool { Brush, Eraser, Eyedropper, Select, Move, Smudge, Restore }
    private static readonly PaintTool[] LayerPaintTools=[PaintTool.Brush,PaintTool.Eraser,PaintTool.Eyedropper,PaintTool.Select,PaintTool.Move];
    private static readonly PaintTool[] ArtPaintTools=[PaintTool.Brush,PaintTool.Smudge,PaintTool.Restore,PaintTool.Eyedropper];
    private string? artLayerId;
    private SourceLayer? ArtSource=>document?.Layers.Find(l=>l.Id==artLayerId && l.IsInitialImage && l.Kind!="group");
    private void ChooseArtSource()
    {
        if(document==null)return;
        var source=document.Layers.Find(l=>l.Id==selectedLayerId);
        while(source?.VectorParentId is {} parent)source=document.Layers.Find(l=>l.Id==parent);
        if(ArtSource==null)artLayerId=(source is {IsInitialImage:true}?source:document.Layers.FirstOrDefault(l=>l.IsInitialImage && l.Kind!="group"))?.Id;
    }
    private readonly ToggleButton paintToggle = new() { Content=Controls.SheetIcon.For("paint",20), Width=38 };
    private readonly TabItem paintTab = new() { Header="Paint" };
    private readonly TextBlock paintTargetLabel = new();
    private readonly ComboBox paintTool = new() { ItemsSource=LayerPaintTools, SelectedIndex=0 };
    private readonly StackPanel paintSelectionActions=new();
    private readonly ComboBox paintPreset = new() { ItemsSource=ParametricBrushDefinition.CreateDefaults(),
        DisplayMemberPath=nameof(ParametricBrushDefinition.Name), SelectedIndex=0 };
    private readonly Slider paintSize = new() { Minimum=1, Maximum=200, Value=18 };
    private readonly Slider paintOpacity = new() { Minimum=1, Maximum=100, Value=100 };
    private readonly Border paintSwatch = new() { Width=24, Height=14, Background=Brushes.Black };
    private Color paintColor=Colors.Black;
    private readonly List<Point> paintPath=[];
    private bool painting;
    private int strokeNumber;
    private readonly SemaphoreSlim paintQueue=new(1,1);
    private sealed record WetStroke(string Layer,string? Patch,Point[] Points,Color Color,double Diameter,double Opacity);
    private readonly List<WetStroke> wetStrokes=[];
    private int paintJobs,paintGeneration;
    private bool CanStartStroke => !busy || paintJobs>0 && CurrentTool is PaintTool.Brush or PaintTool.Eraser or PaintTool.Smudge or PaintTool.Restore;

    private (string? Layer,string? Patch) gestureTarget;
    private PaintTool CurrentTool => (PaintTool)(paintTool.SelectedItem ?? PaintTool.Brush);
    private SourceLayer? PaintOwner => mode=="Art"?ArtSource:selectedFolderId==null && mode=="Source" && EditingLayers
        ? document?.Layers.Find(l=>l.Id==selectedLayerId && !l.IsInitialImage && l.Kind!="group") : null;
    private ReconstructionAttachment? PaintPatch => PaintOwner?.Reconstructions.Find(p=>p.Id==inspectedPatch);
    private PaintBox? SelectedPaint => PaintPatch is {} patch ? patch.PaintSelection : PaintOwner?.PaintSelection;
    private bool PaintActive => mode=="Art" || paintToggle.IsChecked==true && paintTab.IsSelected && mode=="Source" && EditingLayers;

    private void InstallPaintWorkspace(Panel toolbar)
    {
        paintToggle.Style=(Style)FindResource("LayerFocusToggleStyle");
        Identify(paintToggle,L.Get("TbPint"));L.Set(paintToggle,"ToolTip",L.Get("TbPint"));
        toolbar.Children.Add(paintToggle);
        var panel=new StackPanel { Margin=new(12) };
        panel.Children.Add(paintTargetLabel);
        void Field(string label,Control input)
        {
            panel.Children.Add(new TextBlock{Text=label,Margin=new(0,12,0,3)});
            panel.Children.Add(input);
        }
        Field("Tool",paintTool);Field("Brush preset",paintPreset);
        void Range(string title,Slider slider,string unit)
        {
            var label=new TextBlock { Margin=new(0,12,0,3) };
            void Show()=>label.Text=$"{title}   {slider.Value:0}{unit}";
            slider.TickFrequency=1;slider.IsSnapToTickEnabled=true;slider.ValueChanged+=(_,_)=>Show();
            Show();panel.Children.Add(label);panel.Children.Add(slider);
        }
        Range("Diameter",paintSize," px");Range("Opacity",paintOpacity,"%");
        var colorButton=Button("Pick color",()=>
        {
            if(EffectColorPicker.Pick(Shell,paintColor.ToString()) is {} value)
                SetPaintColor((Color)ColorConverter.ConvertFromString(value));
        });
        var colorLabel=new StackPanel{Orientation=Orientation.Horizontal};
        colorLabel.Children.Add(paintSwatch);colorLabel.Children.Add(new TextBlock{Text="  Pick color"});
        colorButton.Content=colorLabel;colorButton.Margin=new(0,12,0,0);panel.Children.Add(colorButton);
        paintSelectionActions.Children.Add(Button("Deselect",()=>SetPaintSelection(null)));
        paintSelectionActions.Children.Add(Button("Delete selected paint",()=>_=DeletePaint()));
        panel.Children.Add(paintSelectionActions);
        paintTool.SelectionChanged+=(_,_)=>paintPreset.IsEnabled=CurrentTool is not PaintTool.Smudge;
        paintTab.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        paintToggle.Click+=(_,_)=>{RefreshPaintPanel();if(paintToggle.IsChecked==true)inspectorTabs.SelectedItem=paintTab;};
        inspectorTabs.SelectionChanged+=(_,e)=>
        {
            if(e.OriginalSource!=inspectorTabs)return;
            if(!PaintActive)
            {
                CancelPaintGesture();
                if(inspectedPatch!=null && inspectorTab.IsSelected)
                    Dispatcher.BeginInvoke(new Action(RefreshInspector));
            }
            else
            {
                if(beforeEffects){ClearComparison();UpdatePreview();}
                Supersede(ref prepareCancellation);previewKey=null;
            }
            imageCanvas.DrawRetouch=PaintActive?DrawRetouch:null;imageCanvas.InvalidateVisual();
        };
        imageCanvas.PreviewMouseLeftButtonDown+=PaintDown;
        imageCanvas.PreviewMouseMove+=PaintMove;
        imageCanvas.PreviewMouseLeftButtonUp+=PaintUp;
        imageCanvas.LostMouseCapture+=(_,_)=>CancelPaintGesture();
    }

    private void RefreshPaintPanel()
    {
        bool art=mode=="Art";
        var tools=art?ArtPaintTools:LayerPaintTools;
        if(!ReferenceEquals(paintTool.ItemsSource,tools))
        {paintTool.ItemsSource=tools;paintTool.SelectedIndex=0;}
        paintToggle.Visibility=art?Visibility.Collapsed:Visibility.Visible;
        paintSelectionActions.Visibility=art?Visibility.Collapsed:Visibility.Visible;
        paintToggle.IsEnabled=EditingLayers && mode=="Source";
        if(art || paintToggle.IsChecked==true && paintToggle.IsEnabled)
        {
            if(!inspectorTabs.Items.Contains(paintTab)){inspectorTabs.Items.Add(paintTab);inspectorTabs.SelectedItem=paintTab;}
            paintTargetLabel.Text=PaintOwner is {} owner ? (PaintPatch==null?owner.Name:$"{owner.Name} / Reconstruction")
                : art?"Select a base image.":"Select an editable layer or reconstruction.";
        }
        else if(inspectorTabs.Items.Contains(paintTab))inspectorTabs.Items.Remove(paintTab);
        if(painting && gestureTarget!=(PaintOwner?.Id,PaintPatch?.Id))CancelPaintGesture();
        imageCanvas.DrawRetouch=PaintActive?DrawRetouch:null;imageCanvas.InvalidateVisual();
    }

    private void SetPaintColor(Color color){paintColor=color;paintSwatch.Background=new SolidColorBrush(color);}
    private void SetPaintSelection(PaintBox? box)
    {
        if(busy || PaintOwner is not {} layer || box==SelectedPaint)return;
        if(PaintPatch is {} patch)patch.PaintSelection=box;else layer.PaintSelection=box;
        MarkEdited(false);imageCanvas.InvalidateVisual();
    }
    private static PaintBox Box(Point a,Point b)
    {
        int x=(int)Math.Floor(Math.Min(a.X,b.X)), y=(int)Math.Floor(Math.Min(a.Y,b.Y));
        return new(x,y,Math.Max(1,(int)Math.Ceiling(Math.Max(a.X,b.X))-x),Math.Max(1,(int)Math.Ceiling(Math.Max(a.Y,b.Y))-y));
    }
    private void CancelPaintGesture()
    {
        if(!painting)return;
        painting=false;paintPath.Clear();
        if(imageCanvas.IsMouseCaptured)imageCanvas.ReleaseMouseCapture();
        imageCanvas.InvalidateVisual();
    }
    private void PaintDown(object sender,MouseButtonEventArgs e)
    {
        if(!PaintActive)return;
        e.Handled=true;
        if(!CanStartStroke || PaintOwner==null)return;
        imageCanvas.Focus();
        var point=imageCanvas.ArtworkPoint(e.GetPosition(imageCanvas));
        if(CurrentTool==PaintTool.Eyedropper)
        {
            if(imageCanvas.SampleArtwork(point) is {} color)SetPaintColor(color);
            return;
        }
        if(CurrentTool==PaintTool.Move && (SelectedPaint is not {} box ||
            !new Rect(box.X,box.Y,box.Width,box.Height).Contains(point)))return;
        gestureTarget=(PaintOwner.Id,PaintPatch?.Id);
        paintPath.Clear();paintPath.Add(point);painting=true;
        imageCanvas.CaptureMouse();imageCanvas.InvalidateVisual();
    }
    private void PaintMove(object sender,MouseEventArgs e)
    {
        if(!painting)return;
        var point=imageCanvas.ArtworkPoint(e.GetPosition(imageCanvas));
        if((paintPath[^1]-point).Length>=.25)paintPath.Add(point);
        imageCanvas.InvalidateVisual();e.Handled=true;
    }
    private async void PaintUp(object sender,MouseButtonEventArgs e)
    {
        if(!painting)return;
        e.Handled=true;
        var end=imageCanvas.ArtworkPoint(e.GetPosition(imageCanvas));
        if(end!=paintPath[^1])paintPath.Add(end);
        var points=paintPath.ToArray();
        CancelPaintGesture();
        if(gestureTarget!=(PaintOwner?.Id,PaintPatch?.Id))return;
        if(CurrentTool==PaintTool.Select){SetPaintSelection(Box(points[0],end));return;}
        var delta=end-points[0];
        if(CurrentTool==PaintTool.Move)
        {
            int dx=(int)Math.Round(delta.X),dy=(int)Math.Round(delta.Y);
            if(dx!=0 || dy!=0)await CommitPaint("move",dx:dx,dy:dy);
            return;
        }
        await CommitPaint(CurrentTool switch {PaintTool.Eraser=>"erase",PaintTool.Smudge=>"smudge",PaintTool.Restore=>"restore",_=>"brush"},points);
    }
    private void DrawRetouch(DrawingContext dc)
    {
        var box=SelectedPaint;
        if(painting && CurrentTool==PaintTool.Select)box=Box(paintPath[0],paintPath[^1]);
        if(box!=null)
        {
            var bounds=new Rect(box.X,box.Y,box.Width,box.Height);
            if(painting && CurrentTool==PaintTool.Move)bounds.Offset(paintPath[^1]-paintPath[0]);
            dc.DrawRectangle(null,new Pen(Brushes.Black,2/imageCanvas.Zoom),bounds);
            dc.DrawRectangle(null,new Pen(Brushes.White,1/imageCanvas.Zoom){DashStyle=DashStyles.Dash},bounds);
        }
        foreach(var wet in wetStrokes)
            if(wet.Layer==PaintOwner?.Id && wet.Patch==PaintPatch?.Id)
                DrawStroke(dc,wet.Points,wet.Color,wet.Diameter,wet.Opacity);
        if(painting && CurrentTool is PaintTool.Brush or PaintTool.Eraser)
            DrawStroke(dc,paintPath,CurrentTool==PaintTool.Eraser?Colors.White:paintColor,paintSize.Value,
                paintOpacity.Value/100*(CurrentTool==PaintTool.Eraser?.4:1));
        if(painting && CurrentTool is PaintTool.Smudge or PaintTool.Restore)
            dc.DrawEllipse(null,new Pen(Brushes.Gray,1/imageCanvas.Zoom),paintPath[^1],paintSize.Value/2,paintSize.Value/2);
    }
    private static void DrawStroke(DrawingContext dc,IReadOnlyList<Point> points,Color color,double diameter,double opacity)
    {
        var brush=new SolidColorBrush(color);
        var pen=new Pen(brush,diameter){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        dc.PushOpacity(opacity);
        if(points.Count==1)dc.DrawEllipse(brush,null,points[0],diameter/2,diameter/2);
        else
        {
            var path=new StreamGeometry();
            using(var g=path.Open()){g.BeginFigure(points[0],false,false);for(int i=1;i<points.Count;i++)g.LineTo(points[i],true,true);}
            dc.DrawGeometry(null,pen,path);
        }
        dc.Pop();
    }
    private bool HandlePaintKey(Key key,object? source)
    {
        if(!PaintActive || source is TextBoxBase || Keyboard.Modifiers!=ModifierKeys.None)return false;
        if(key==Key.Delete && mode!="Art"){_=DeletePaint();return true;}
        if(key==Key.Escape && !busy){if(painting)CancelPaintGesture();else SetPaintSelection(null);return true;}
        return false;
    }
    private Task DeletePaint()=>SelectedPaint!=null?CommitPaint("delete"):Task.CompletedTask;

    private async Task CommitPaint(string action,Point[]? points=null,int dx=0,int dy=0)
    {
        if(document==null || busy && (paintJobs==0 || points==null) || PaintOwner is not {} layer)return;
        string layerId=layer.Id;
        bool baseArt=mode=="Art";
        string? attachmentId=PaintPatch?.Id;
        var preset=(ParametricBrushDefinition)paintPreset.SelectedItem;
        var color=paintColor;
        double diameter=paintSize.Value,opacity=paintOpacity.Value/100;
        int number=++strokeNumber,width=document.Width,height=document.Height;
        var wet=points==null || action is "smudge" or "restore" ? null : new WetStroke(layerId,attachmentId,points,action=="erase"?Colors.White:color,
            diameter,action=="erase"?.4*opacity:opacity);
        int generation=paintGeneration;
        paintJobs++;
        if(wet!=null)wetStrokes.Add(wet);
        imageCanvas.InvalidateVisual();
        await paintQueue.WaitAsync();
        try
        {
            if(shuttingDown || generation!=paintGeneration || document?.Layers.All(l=>l.Id!=layerId)!=false)return;
            await RunBusy("Applying paint",async token=>
            {
                string? stamp=null;
                int x=0,y=0;
                try
                {
                    if(points!=null && action!="smudge")
                    {
                        var raster=await Task.Run(()=>RenderPaint(points,preset,color,diameter,opacity,number,width,height,token),token);
                        if(raster==null)return;
                        stamp=$"paint-input/{Guid.NewGuid():N}.png";
                        var file=worker.Asset(stamp);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        await File.WriteAllBytesAsync(file,raster.Value.Data,token);
                        (x,y)=(raster.Value.X,raster.Value.Y);
                    }
                    var updated=await worker.Send<Document>(baseArt?"edit_base_art":"edit_layer_paint",document,token:token,
                        options:new{layerId,attachmentId,action,stamp,x,y,dx,dy,diameter,opacity,
                            points=action=="smudge"?points?.Select(p=>new[]{p.X,p.Y}).ToArray():null});
                    token.ThrowIfCancellationRequested();
                    document=updated;graph.Bind(updated);MarkEdited(false);RefreshList();RefreshInspector();UpdatePreview();
                }
                finally
                {
                    if(token.IsCancellationRequested)paintGeneration++;
                    if(stamp!=null)File.Delete(worker.Asset(stamp));
                }
            });
        }
        finally
        {
            if(wet!=null)wetStrokes.Remove(wet);
            paintJobs--;paintQueue.Release();imageCanvas.InvalidateVisual();
        }
    }
    private static (byte[] Data,int X,int Y)? RenderPaint(Point[] points,ParametricBrushDefinition preset,Color color,
        double diameter,double opacity,int number,int width,int height,CancellationToken token)
    {
        double scale=Math.Clamp(diameter*preset.SizeMultiplier,1,200);
        var sizes=Enumerable.Repeat(diameter*preset.SizeMultiplier/scale,points.Length).ToArray();
        var distances=new double[points.Length];
        for(int i=1;i<points.Length;i++)distances[i]=distances[i-1]+(points[i]-points[i-1]).Length;
        var brush=preset with { RenderMode=BrushRenderMode.ParametricAlpha, SizeMultiplier=sizes[0] };
        var stroke=new RegionBrushStroke(number,[],points,distances,sizes,sizes,distances[^1],color,color,new StreamGeometry());
        var raster=ParametricAlphaBrushRenderer.Render(stroke,brush,width,height,token,scale,Math.Clamp(Environment.ProcessorCount,1,8));
        if(raster==null)return null;
        var bitmap=new FormatConvertedBitmap(raster.Bitmap,PixelFormats.Bgra32,null,0);
        int stride=bitmap.PixelWidth*4;
        var bytes=new byte[stride*bitmap.PixelHeight];bitmap.CopyPixels(bytes,stride,0);
        for(int i=3;i<bytes.Length;i+=4)bytes[i]=(byte)Math.Round(bytes[i]*opacity);
        var final=BitmapSource.Create(bitmap.PixelWidth,bitmap.PixelHeight,96,96,PixelFormats.Bgra32,null,bytes,stride);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(final));
        using var stream=new MemoryStream();encoder.Save(stream);
        return (stream.ToArray(),(int)raster.DocumentBounds.X,(int)raster.DocumentBounds.Y);
    }
}
