using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    private Action<Rect>? placeFill;
    private string? placementKind;
    private Point? placementStart;
    private Point placementEnd;

    internal void BeginFillPlacement(string kind, Action<Rect> insert)
    {
        CancelDrawing();
        placementKind=kind;
        placeFill=insert;
        Focus();
        Cursor=Cursors.Cross;
    }

    private void CancelFillPlacement()
    {
        if(placeFill==null)return;
        placeFill=null;placementStart=null;placementKind=null;
        Cursor=Cursors.Hand;
        if(IsMouseCaptured)ReleaseMouseCapture();
        InvalidateVisual();
    }

    private void PreviewFillPlacement(DrawingContext dc)
    {
        if(placementStart is not {} start)return;
        var rect=new Rect(start,placementEnd);
        var ink=new Pen(Brush("TextBrush"),2);
        if(placementKind=="rectangle"){dc.DrawRectangle(null,ink,rect);return;}
        double side=Math.Min(rect.Width,rect.Height);
        rect=new Rect(rect.X+(rect.Width-side)/2,rect.Y+(rect.Height-side)/2,side,side);
        double rounding=placementKind=="circle"?side/2:side/4;
        dc.DrawRoundedRectangle(null,ink,rect,rounding,rounding);
    }

    private void FinishFillPlacement(Point end)
    {
        if(placementStart is not {} start || placeFill is not {} insert)return;
        var a=viewport.ViewToDocument(new(start.X,start.Y));
        var b=viewport.ViewToDocument(new(end.X,end.Y));
        CancelFillPlacement();
        var rect=new Rect(new Point(a.X,a.Y),new Point(b.X,b.Y));
        if(rect.Width>=1 && rect.Height>=1)insert(rect);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        CancelFillPlacement();
        base.OnLostKeyboardFocus(e);
    }
}
