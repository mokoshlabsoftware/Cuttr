namespace Cuttr.App.Geometry;

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public PointD Center => new(X + (Width / 2), Y + (Height / 2));
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(PointD point) =>
        point.X >= Left && point.X < Right &&
        point.Y >= Top && point.Y < Bottom;
}


