using System.Windows;
using TracerLab.Imaging.Regions;

namespace TracerLab.Imaging.Brushes;

/// <summary>Inverse maps covered pixels into arc length and signed distance across a curved stroke.</summary>
internal sealed class StrokeTextureWarp
{
    internal readonly record struct Sample(float Along, float Across, float Radius);
    internal readonly record struct Window(int Id, int First, int Last);
    private readonly record struct Segment(Point A, Vector Direction, double Length, double Start, double End);
    private readonly record struct Entry(int WindowId, Sample Value);

    private readonly Segment[] _segments;
    private readonly IReadOnlyList<ParametricAlphaBrushRenderer.Dab> _dabs;
    private readonly Entry[] _cache;
    private readonly double _span;

    internal StrokeTextureWarp(RegionBrushStroke stroke, IReadOnlyList<ParametricAlphaBrushRenderer.Dab> dabs, int width, int height)
    {
        _dabs = dabs;
        _span = Math.Max(4, dabs[0].NominalDiameter);
        int pixels = checked(width * height);
        _cache = pixels <= 4 * 1024 * 1024 ? new Entry[pixels] : [];
        List<Segment> segments = [];
        // Short chunks bound simplification cost while retaining sharp turns and reversals.
        for (int first = 0; first < stroke.Centerline.Count - 1; first += 48)
            Simplify(first, Math.Min(first + 48, stroke.Centerline.Count - 1));
        _segments = segments.ToArray();

        void Simplify(int first, int last)
        {
            Point a = stroke.Centerline[first], b = stroke.Centerline[last];
            Vector delta = b - a;
            double chord = delta.Length, start = stroke.CumulativeDistances[first], end = stroke.CumulativeDistances[last];
            if (end <= start) return;
            // Compare at the same arc fraction, so a retraced straight segment is retained too.
            int split = -1;
            double largest = 0.15 * 0.15;
            for (int i = first + 1; i < last; i++)
            {
                double t = (stroke.CumulativeDistances[i] - start) / (end - start);
                double error = (stroke.Centerline[i] - (a + t * delta)).LengthSquared;
                if (error > largest) { largest = error; split = i; }
            }
            if (split >= 0) { Simplify(first, split); Simplify(split, last); }
            else if (chord > 1e-9) segments.Add(new(a, delta / chord, chord, start, end));
        }
    }

    internal Window WindowAt(double distance)
    {
        int bucket = (int)Math.Floor(distance / _span);
        return new(bucket + 1, SegmentAt((bucket - 1) * _span), SegmentAt((bucket + 2) * _span));
    }

    private int SegmentAt(double distance)
    {
        int low = 0, high = _segments.Length - 1;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_segments[mid].End < distance) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    internal Sample At(int pixel, double x, double y, Window window)
    {
        // Tile workers own disjoint pixels. A crossing gets a fresh projection when the
        // later branch enters a different arc window.
        if (_cache.Length > 0 && _cache[pixel].WindowId == window.Id) return _cache[pixel].Value;
        double best = double.PositiveInfinity, along = 0, across = 0;
        for (int i = window.First; i <= window.Last && i < _segments.Length; i++)
        {
            var s = _segments[i];
            double dx = x - s.A.X, dy = y - s.A.Y;
            double projection = dx * s.Direction.X + dy * s.Direction.Y;
            double at = Math.Clamp(projection, 0, s.Length);
            double ex = dx - at * s.Direction.X, ey = dy - at * s.Direction.Y;
            double squared = ex * ex + ey * ey;
            if (squared >= best) continue;
            best = squared;
            double normal = dy * s.Direction.X - dx * s.Direction.Y;
            across = Math.CopySign(Math.Sqrt(squared), normal);
            along = s.Start + (s.End - s.Start) * (at / s.Length);
            if ((i == 0 && projection < 0) || (i == _segments.Length - 1 && projection > s.Length))
            {
                along += projection - at;
                across = normal;
            }
        }
        var value = new Sample((float)along, (float)across, (float)RadiusAt(along));
        if (_cache.Length > 0) _cache[pixel] = new(window.Id, value);
        return value;
    }

    private double RadiusAt(double distance)
    {
        int first = 0, last = _dabs.Count - 1;
        while (last - first > 1)
        {
            int mid = first + (last - first) / 2;
            if (_dabs[mid].Distance < distance) first = mid;
            else last = mid;
        }
        var a = _dabs[first];
        var b = _dabs[last];
        double t = Math.Clamp((distance - a.Distance) / Math.Max(1e-9, b.Distance - a.Distance), 0, 1);
        return a.MajorRadius + (b.MajorRadius - a.MajorRadius) * t;
    }
}
