using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cuttr.App.Controls;

public sealed partial class ImageCanvas
{
    internal bool HasDraftPixels=>draftPixels!=null;
    internal bool HasLattice=>latticeFrame!=null;
    private string? draftOwner;
    private BitmapSource? draftPixels;
    private Rect? draftBounds;
    internal void SetDraftPixels(string? owner,BitmapSource? pixels,Rect? bounds=null)
    {draftOwner=owner;draftPixels=pixels;draftBounds=bounds;imageDrawing=null;InvalidateVisual();}
    internal void ClearDraft(WriteableBitmap? pixels)
    {if(pixels!=null && ReferenceEquals(draftPixels,pixels))SetDraftPixels(null,null);}
    private Rect? latticeFrame;
    private ReconstructionLattice? lattice;
    private Action? latticeChanged;
    private Vector latticeGrab;
    private int latticePoint=-1;
    internal void SetLattice(Rect? frame,ReconstructionLattice? warp,Action? changed)
    {
        if(latticePoint>=0){latticePoint=-1;ReleaseMouseCapture();}
        latticeFrame=frame;lattice=warp;latticeChanged=changed;
        InvalidateVisual();
    }
    private Point LatticeView(Point unit)
    {
        var r=latticeFrame!.Value;
        var p=viewport.DocumentToView(new(r.X+r.Width*unit.X,r.Y+r.Height*unit.Y));
        return new(p.X,p.Y);
    }
    private Point LatticeUnit(Point view)
    {
        var r=latticeFrame!.Value;
        var p=viewport.ViewToDocument(new(view.X,view.Y));
        return new((p.X-r.X)/r.Width,(p.Y-r.Y)/r.Height);
    }
    private void DrawLattice(DrawingContext dc)
    {
        if(lattice is not {} warp)return;
        var grid=new StreamGeometry();
        using(var path=grid.Open())
        {
            void Line(int x,int y,int dx,int dy)
            {
                path.BeginFigure(LatticeView(warp.Node(x,y)),false,false);
                for(int n=0;n<ReconstructionLattice.Intervals;n++)
                {x+=dx;y+=dy;path.LineTo(LatticeView(warp.Node(x,y)),true,false);}
            }
            for(int x=0;x<=ReconstructionLattice.Intervals;x+=warp.StepX)Line(x,0,0,1);
            for(int y=0;y<=ReconstructionLattice.Intervals;y+=warp.StepY)Line(0,y,1,0);
        }
        dc.DrawGeometry(null,new Pen(Brushes.Black,3),grid);
        dc.DrawGeometry(null,new Pen(Brushes.White,1),grid);
        var rim=new Pen(Brushes.Black,2);
        for(int i=0;i<warp.Rows*warp.Columns;i++)
        {
            var p=LatticeView(warp.Handle(i));
            dc.DrawEllipse(Brushes.White,rim,p,7,7);
            dc.DrawEllipse(Brushes.Black,null,p,i==latticePoint?4:2,i==latticePoint?4:2);
        }
    }
    private bool BeginLattice(Point view)
    {
        if(lattice is not {} warp || IsBusy || !IsEnabled)return false;
        int nearest=-1;double distance=11;
        for(int i=0;i<warp.Rows*warp.Columns;i++)
        {
            double d=(view-LatticeView(warp.Handle(i))).Length;
            if(d<distance){nearest=i;distance=d;}
        }
        if(nearest<0)return false;
        latticePoint=nearest;latticeGrab=warp.Handle(nearest)-LatticeUnit(view);
        CaptureMouse();InvalidateVisual();return true;
    }
    private void MoveLattice(Point view)
    {
        var warp=lattice!;
        var delta=LatticeUnit(view)+latticeGrab-warp.Handle(latticePoint);
        if(delta.LengthSquared<1e-14)return;
        warp.Move(latticePoint,delta);InvalidateVisual();latticeChanged?.Invoke();
    }
}
