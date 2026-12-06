using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App.Controls;

public sealed class SheetIcon : Border
{
    private static readonly string[] Names=["eye","isolate","regions","points","outline","filler","effects","lattice",
        "newFolder","delete","plus","close","up","down","right","dock","scissors","folder","openFolder","merge",
        "help","check","more","list","minus","maximize","restore","target","mask","curve","settings","grip",
        "anchorMode","loopMode","elementMode","workingLayers","outputLayers","layerPanel","samPreview",
        "paint","undo","redo","fitView","actualSize",
        "familyFolder","curvesFolder","fillerFolder","debugFolder","recipe","commonFolder","edgeMode"];
    private static readonly BitmapSource Atlas=new BitmapImage(new Uri("pack://application:,,,/Cuttr.App;component/Assets/IconSheets/icons.png"));
    private static readonly Dictionary<string,ImageBrush> Masks=[];
    public static readonly DependencyProperty KindProperty=DependencyProperty.Register(nameof(Kind),typeof(string),typeof(SheetIcon),
        new PropertyMetadata("",(d,e)=>((SheetIcon)d).UpdateMask((string)e.NewValue)));
    public string Kind{get=>(string)GetValue(KindProperty);set=>SetValue(KindProperty,value);}
    static SheetIcon()
    {
        WidthProperty.OverrideMetadata(typeof(SheetIcon),new FrameworkPropertyMetadata(16d));
        HeightProperty.OverrideMetadata(typeof(SheetIcon),new FrameworkPropertyMetadata(16d));
    }
    public SheetIcon()
    {
        VerticalAlignment=VerticalAlignment.Center;HorizontalAlignment=HorizontalAlignment.Center;IsHitTestVisible=false;
        // A reparented layer row or a standalone badge may have no button template.
        // Always have themed ink available while the visual ancestor binding resolves.
        SetResourceReference(TextElement.ForegroundProperty, "PanelIconInk");
        var foreground = new PropertyPath("(0)", TextElement.ForegroundProperty);
        SetBinding(BackgroundProperty, new PriorityBinding { Bindings =
        {
            new Binding { Path = foreground, RelativeSource = new RelativeSource(
                RelativeSourceMode.FindAncestor, typeof(InverseSurface), 1) },
            new Binding { Path = foreground, RelativeSource = RelativeSource.Self }
        } });
    }
    private void UpdateMask(string name)
    {
        int i=Array.IndexOf(Names,name);if(i<0){OpacityMask=Brushes.Transparent;return;}
        if(!Masks.TryGetValue(name,out var mask))
        {
            var tile=new CroppedBitmap(Atlas,new Int32Rect(i%4*64,i/4*64,64,64));tile.Freeze();
            mask=new ImageBrush(tile){Stretch=Stretch.Uniform};mask.Freeze();Masks[name]=mask;
        }
        OpacityMask=mask;
    }
    public static SheetIcon For(string name,double size=16)=>new(){Kind=name,Width=size,Height=size};
}
