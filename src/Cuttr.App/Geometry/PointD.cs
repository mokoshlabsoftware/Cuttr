namespace Cuttr.App.Geometry;

public readonly record struct PointD(double X, double Y)
{
    public static PointD operator +(PointD point, SizeD delta) =>
        new(point.X + delta.Width, point.Y + delta.Height);

    public static SizeD operator -(PointD left, PointD right) =>
        new(left.X - right.X, left.Y - right.Y);
}


