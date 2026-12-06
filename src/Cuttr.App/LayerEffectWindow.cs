using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Cuttr.App;

internal sealed class LayerEffectWindow : Window
{
    internal LayerEffectWindow(LayerEffect draft,string? imagePath)
    {
        Title=MainWindow.EffectTitle(draft.Kind);Width=440;Height=630;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;LicenseWindowParts.ApplyTheme(this);
        var root=new DockPanel();var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var apply=new Button{Content="Apply",MinWidth=80,IsDefault=true};
        var panel=new LayerEffectPanel(draft,imagePath);
        apply.Click+=(_,_)=>{if(panel.InputsValid())DialogResult=true;};
        actions.Children.Add(apply);actions.Children.Add(new Button{Content="Cancel",MinWidth=80,IsCancel=true});
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});Content=root;
    }
}
internal sealed class LayerEffectPanel : StackPanel
{
    private StackPanel fields=new(){Margin=new(4)};
    private readonly LayerEffect fx;
    private readonly List<Func<bool>> validators=[];
    private static readonly string[] Modes=["Normal","Multiply","Screen","Overlay","Darken","Lighten","Add","Difference","Color","Hue","Saturation","Luminosity","Soft Light","Hard Light","Color Dodge","Color Burn","Exclusion"];
    private static readonly string[] Ranges=["Reds","Yellows","Greens","Cyans","Blues","Magentas","Whites","Neutrals","Blacks"];
    private readonly Action? changed;
    private readonly HashSet<string>? openSections;
    internal LayerEffectPanel(LayerEffect draft,string? imagePath,Action? changed=null, HashSet<string>? openSections=null, UIElement? latticeControls=null)
    {
        fx=draft;this.openSections=openSections;Children.Add(fields);
        if(latticeControls!=null){Section("Lattice");fields.Children.Add(latticeControls);}
        if(fx.Kind=="reconstruction")
        {
            Section("Reconstruction mask");
            Number("Outline (px)","outlinePx",0,64,2);Number("Feather (px)","featherPx",0,64,2);
        }
        if(fx.Kind=="lattice"){Section("Lattice FFD");Lattice(imagePath);}
        if(fx.Kind=="reconstruction"){Section("Tone");Number("Brightness","brightness",-100,100,0);Number("Contrast","contrast",-100,100,0);}
        if(fx.Kind is "reconstruction" or "selectiveColor"){Section("Selective Color");Selective();}
        if(fx.Kind is "reconstruction" or "smartBlur")
        {
            Section("Smart Blur"); Number("Radius (px)","radius",0,16,0); Number("Color threshold","threshold",0,255,20);
        }
        if(fx.Kind is not ("reconstruction" or "lattice" or "selectiveColor" or "smartBlur"))Native();
        this.changed=changed;
    }
    internal bool InputsValid()=>validators.All(check=>check());
    private void Section(string title)
    {
        if(openSections==null)
        {
            fields.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,Margin=new(0,12,0,6)});
            return;
        }
        fields=new StackPanel{Margin=new(6,3,2,6)};
        var fold=new Expander{Header=title,Content=fields,IsExpanded=openSections.Contains(title),Margin=new(0,4,0,0)};
        fold.Expanded+=(_,_)=>openSections.Add(title);
        fold.Collapsed+=(_,_)=>openSections.Remove(title);
        Children.Add(fold);
    }
    private void Row(string label,UIElement control)
    {
        var grid=new Grid{Margin=new(0,2,0,2)};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(110)});
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
        Grid.SetColumn(control,1);grid.Children.Add(control);fields.Children.Add(grid);
        if(control is FrameworkElement element)System.Windows.Automation.AutomationProperties.SetName(element,label);
    }
    private void Number(string label,string key,int min,int max,double fallback,double scale=1)
    {
        double initial=fx.Get(key,fallback/scale)*scale;
        Numeric(label,min,max,initial,value=>{if(scale==1)fx.Set(key,(int)Math.Round(value));else fx.Set(key,value/scale);});
    }
    private Action<double> Numeric(string label,int min,int max,double initial,Action<double> set)
    {
        var panel=new DockPanel();
        var box=new TextBox{Width=49,VerticalContentAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(box,Dock.Right);panel.Children.Add(box);
        var slider=new Slider{Minimum=min,Maximum=max,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)};
        panel.Children.Add(slider);Row(label,panel);
        bool changing=false;
        bool Valid()=>int.TryParse(box.Text,out var n) && n>=min && n<=max;
        validators.Add(Valid);
        void Set(double value)
        {
            changing=true;
            slider.Value=value;box.Text=Math.Round(value).ToString(CultureInfo.InvariantCulture);
            changing=false;
        }
        Set(initial);set(initial);
        slider.ValueChanged+=(_,_)=>{if(!changing){Set(slider.Value);set(slider.Value);if(InputsValid())changed?.Invoke();}};
        box.TextChanged+=(_,_)=>{if(changing)return;if(Valid()){changing=true;slider.Value=int.Parse(box.Text);set(slider.Value);changing=false;}if(InputsValid())changed?.Invoke();};
        return Set;
    }
    private void Choice(string label,string[] choices,string current,Action<string> set)
    {
        var input=new ComboBox{ItemsSource=choices,SelectedItem=current};Row(label,input);
        input.SelectionChanged+=(_,_)=>{if(input.SelectedItem is string value)set(value);};
        set(current);
    }
    private void Selective()
    {
        var adjustments=fx.Get("corrections",new Dictionary<string,double[]>());
        string range="Neutrals"; var refresh=new List<Action<double>>();
        double[] Values()=>adjustments.TryGetValue(range,out var v)?v:new double[4];
        Choice("Color range",Ranges,range,value=>{range=value;for(int i=0;i<refresh.Count;i++)refresh[i](Values()[i]);});
        string[] labels=["Cyan","Magenta","Yellow","Black"];
        for(int i=0;i<4;i++)
        {
            int channel=i;
            refresh.Add(Numeric(labels[i],-100,100,Values()[i],v=>
            {
                var values=Values();values[channel]=v;adjustments[range]=values;fx.Set("corrections",adjustments);
            }));
        }
    }
    private void Lattice(string? imagePath)
    {
        var offsets=fx.Get("offsets",new double[18]);
        fx.Set("offsets",offsets);
        var canvas=new Canvas{Width=308,Height=205,Background=Brushes.DimGray,ClipToBounds=true,HorizontalAlignment=HorizontalAlignment.Center};
        double w=260,h=155;
        if(imagePath!=null)
        {
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.UriSource=new Uri(imagePath);
            bitmap.DecodePixelWidth=400;bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.EndInit();bitmap.Freeze();
            double ratio=Math.Min(w/bitmap.PixelWidth,h/bitmap.PixelHeight);
            w=ratio*bitmap.PixelWidth;h=ratio*bitmap.PixelHeight;
            var img=new Image{Source=bitmap,Width=w,Height=h};Canvas.SetLeft(img,(308-w)/2);Canvas.SetTop(img,(205-h)/2);canvas.Children.Add(img);
        }
        Point Position(int i)=>new((308-w)/2+(i%3*.5+offsets[i*2])*w,(205-h)/2+(i/3*.5+offsets[i*2+1])*h);
        var segments=new List<(Line Line,int A,int B)>();
        void Edge(int a,int b){var line=new Line{Stroke=Brushes.White,StrokeThickness=1,IsHitTestVisible=false};canvas.Children.Add(line);segments.Add((line,a,b));}
        for(int i=0;i<9;i++){if(i%3<2)Edge(i,i+1);if(i<6)Edge(i,i+3);}
        var points=new List<Thumb>();
        void Draw()
        {
            foreach(var (line,a,b) in segments){var p=Position(a);var q=Position(b);line.X1=p.X;line.Y1=p.Y;line.X2=q.X;line.Y2=q.Y;}
            for(int i=0;i<points.Count;i++){var p=Position(i);Canvas.SetLeft(points[i],p.X-5);Canvas.SetTop(points[i],p.Y-5);}
        }
        for(int i=0;i<9;i++)
        {
            int k=i;var thumb=new Thumb{Width=11,Height=11,Cursor=System.Windows.Input.Cursors.SizeAll,ToolTip="Lattice point "+(k+1)};
            thumb.DragDelta+=(_,e)=>{offsets[k*2]=Math.Clamp(offsets[k*2]+e.HorizontalChange/w,-.24,.24);offsets[k*2+1]=Math.Clamp(offsets[k*2+1]+e.VerticalChange/h,-.24,.24);fx.Set("offsets",offsets);Draw();};
            points.Add(thumb);canvas.Children.Add(thumb);
        }
        Draw();fields.Children.Add(canvas);
        var reset=new Button{Content="Reset lattice",HorizontalAlignment=HorizontalAlignment.Right};
        reset.Click+=(_,_)=>{Array.Clear(offsets);fx.Set("offsets",offsets);Draw();};fields.Children.Add(reset);
    }
    private void ColorField(string label,string initial,Action<string> set)
    {
        var panel=new DockPanel();var swatch=new Border{Width=24,Margin=new(0,2,6,2)};
        var choose=new Button{Content=swatch,Padding=new(1),ToolTip="Choose color"};
        DockPanel.SetDock(choose,Dock.Left);panel.Children.Add(choose);var input=new TextBox{Text=initial};
        choose.Click+=(_,_)=>{if(EffectColorPicker.Pick(Window.GetWindow(this),Valid()?input.Text:initial) is string picked)input.Text=picked;};panel.Children.Add(input);Row(label,panel);
        bool Valid()=>System.Text.RegularExpressions.Regex.IsMatch(input.Text,"^#[0-9a-fA-F]{8}$");
        validators.Add(Valid);
        void Update(){if(Valid()){set(input.Text);swatch.Background=(Brush)new BrushConverter().ConvertFromString(input.Text)!;}if(InputsValid())changed?.Invoke();}
        input.TextChanged+=(_,_)=>Update();Update();
    }
    private void Flag(string label,string key,bool fallback)
    {
        var box=new CheckBox{Content=label,IsChecked=fx.Get(key,fallback)};
        fx.Set(key,box.IsChecked==true);
        box.Click+=(_,_)=>fx.Set(key,box.IsChecked==true);fields.Children.Add(box);
    }
    private void Native()
    {
        string k=fx.Kind;
        Number("Opacity (%)","opacity",0,100,100,100);
        if(k is not ("Skew" or "Perspective" or "Pinch" or "LensBlur"))
            Choice("Blend",Modes,fx.Get("blendMode",k is "InnerLight" or "OuterLight"?"Screen":"Normal"),v=>fx.Set("blendMode",v));
        if(k is "ColorOverlay" or "Outline" or "Shadow" or "OuterLight" or "InnerLight")
            ColorField("Color (ARGB)",fx.Get("colorHex",k is "OuterLight" or "InnerLight"?"#FFFFFFFF":"#FF000000"),v=>fx.Set("colorHex",v));
        if(k is "Outline" or "OuterLight")Number("Width","width",0,64,2);
        if(k=="Outline")
        {
            Choice("Placement",["Center","Inward","Outward"],fx.Get("placement","Center"),v=>fx.Set("placement",v));
            Choice("Shape",["Square","Round"],fx.Get("outlineShape","Square"),v=>fx.Set("outlineShape",v));
        }
        if(k is "InnerLight" or "Shadow")
        {
            int limit=k=="Shadow"?512:4096;
            Number("Offset X","offsetX",-limit,limit,k=="Shadow"?2:0);Number("Offset Y","offsetY",-limit,limit,k=="Shadow"?2:8);
        }
        if(k is "BoxBlur" or "InnerLight")Flag("Affect outline","affectOutline",false);
        if(k=="InnerLight")
        {
            Number("Cutout","cutout",0,256,0);Flag("Soft light","blurEnabled",true);
            ColorField("Light color",fx.Get("blurColorHex","#FFFFFFFF"),v=>fx.Set("blurColorHex",v));
            Number("Light opacity (%)","blurOpacity",0,100,100,100);
            Choice("Light blend",Modes,fx.Get("blurBlendMode","Screen"),v=>fx.Set("blurBlendMode",v));
        }
        if(k is "BoxBlur" or "InnerLight" or "OuterLight" or "Shadow" or "LensBlur")Number("Blur","blur",0,128,k=="LensBlur"?4:k=="InnerLight"?12:2);
        if(k=="LensBlur")Number("Aberration","aberration",0,64,8);
        if(k=="Skew"){Number("Horizontal (°)","skewX",-60,60,0);Number("Vertical (°)","skewY",-60,60,0);}
        if(k=="Perspective"){Number("Horizontal (%)","perspectiveX",-45,45,0,100);Number("Vertical (%)","perspectiveY",-45,45,0,100);}
        if(k=="Pinch")Number("Amount (%)","amount",-100,100,50,100);
        if(k=="GradientOverlay")Gradient();
    }
    private sealed class GradientSpec
    {
        public string InputChannel {get;set;}="RGB";
        public List<GradientStopSpec> Stops {get;set;}=[new(),new(){Offset=1,ColorHex="#FFFFFFFF"}];
    }
    private sealed class GradientStopSpec {public double Offset {get;set;} public string ColorHex {get;set;}="#FF000000";}
    private void Gradient()
    {
        var g=fx.Get("gradient",new GradientSpec());
        void Save()=>fx.Set("gradient",g);
        Choice("Input channel",["RGB","Red","Green","Blue"],g.InputChannel,v=>{g.InputChannel=v;Save();});
        void Stop(GradientStopSpec s)
        {
            Numeric("Position (%)",0,100,s.Offset*100,v=>{s.Offset=v/100;Save();});
            ColorField("Stop color",s.ColorHex,v=>{s.ColorHex=v;Save();});
        }
        foreach(var s in g.Stops)Stop(s);
        var add=new Button{Content="+ Gradient stop"};add.Click+=(_,_)=>{var s=new GradientStopSpec{Offset=.5,ColorHex="#FF808080"};g.Stops.Add(s);Stop(s);Save();};fields.Children.Add(add);
    }
}
