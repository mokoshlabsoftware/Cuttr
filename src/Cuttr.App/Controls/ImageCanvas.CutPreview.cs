using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    internal Func<RegionItem,Task<ImageItem?>>? CutPreviewSource { get; set; }
    private sealed class CutPreview(RegionItem item,System.Windows.Media.Geometry original)
    {
        internal readonly RegionItem Item=item;
        internal ImageItem? Source;
        internal readonly System.Windows.Media.Geometry Original=original;
        internal BitmapSource? Pixels;
    }
    private CutPreview? edgePreview;
    private async void BeginCutPreview()
    {
        if(activeRegion is not {} item || edgePreview?.Item.Region==item.Region || CutPreviewSource is not {} resolve)return;
        var preview=edgePreview=new(item,FillGeometry(item.Region));
        try
        {
            var source=await resolve(item);
            if(edgePreview!=preview)return;
            if(source==null){edgePreview=null;return;}
            preview.Source=source;
            preview.Pixels=await ImageAssetCache.GetAsync(source.Path,(int)Math.Min(2048,source.Bounds.Width));
            if(edgePreview==preview){imageDrawing=null;InvalidateVisual();}
        }
        catch(Exception error){AppLog.Write("Cut edge preview",error.Message);}
    }
    private bool DrawCutPreview(DrawingContext dc,ImageItem item)
    {
        if(draftPixels!=null && item.Id==draftOwner)return false;
        if(edgePreview is not {} p || item.Id!=p.Item.Region.LayerId || p.Item.AlphaPath!=item.Path)return false;
        var current=FillGeometry(p.Item.Region);
        if(ReferenceEquals(current,p.Original))return false;
        var offset=p.Item.Bounds.TopLeft;
        dc.PushTransform(new TranslateTransform(offset.X,offset.Y));
        var bounds=item.Bounds;bounds.Offset(-offset.X,-offset.Y);
        var removed=new CombinedGeometry(GeometryCombineMode.Exclude,p.Original,current);
        dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(bounds),removed));
        dc.DrawImage(images[item.Path],bounds);dc.Pop();
        if(p.Pixels!=null && p.Source is {} sourceImage)
        {
            var added=new CombinedGeometry(GeometryCombineMode.Exclude,current,p.Original);
            dc.PushClip(added);
            var source=sourceImage.Bounds;source.Offset(-offset.X,-offset.Y);
            dc.DrawImage(p.Pixels,source);dc.Pop();
        }
        dc.Pop();return true;
    }
}
