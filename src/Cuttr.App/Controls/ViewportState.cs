using Cuttr.App.Geometry;

namespace Cuttr.App.Viewport;

public sealed class ViewportState
{
    public const double DefaultMinimumZoom = 0.0001;
    public const double DefaultMaximumZoom = 1024;

    public ViewportState(
        double minimumZoom = DefaultMinimumZoom,
        double maximumZoom = DefaultMaximumZoom)
    {
        if (!double.IsFinite(minimumZoom) || minimumZoom <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumZoom));
        }

        if (!double.IsFinite(maximumZoom) || maximumZoom <= minimumZoom)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumZoom));
        }

        MinimumZoom = minimumZoom;
        MaximumZoom = maximumZoom;
    }

    public double ViewWidth { get; private set; }
    public double ViewHeight { get; private set; }
    public PointD Center { get; private set; }
    public double Zoom { get; private set; } = 1;
    public double MinimumZoom { get; }
    public double MaximumZoom { get; }

    public RectD VisibleDocumentBounds
    {
        get
        {
            if (ViewWidth <= 0 || ViewHeight <= 0)
            {
                return new RectD(Center.X, Center.Y, 0, 0);
            }

            var width = ViewWidth / Zoom;
            var height = ViewHeight / Zoom;
            return new RectD(
                Center.X - (width / 2),
                Center.Y - (height / 2),
                width,
                height);
        }
    }

    public void Resize(double width, double height)
    {
        if (!double.IsFinite(width) || width < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (!double.IsFinite(height) || height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        ViewWidth = width;
        ViewHeight = height;
    }

    public void SetCenter(PointD center)
    {
        EnsureFinite(center);
        Center = center;
    }

    public void SetZoom(double zoom)
    {
        if (!double.IsFinite(zoom) || zoom <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zoom));
        }

        Zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
    }

    public void SetZoomAt(PointD viewAnchor, double requestedZoom)
    {
        EnsureFinite(viewAnchor);
        var documentAnchor = ViewToDocument(viewAnchor);
        SetZoom(requestedZoom);
        var viewCenter = new PointD(ViewWidth / 2, ViewHeight / 2);
        Center = new PointD(
            documentAnchor.X - ((viewAnchor.X - viewCenter.X) / Zoom),
            documentAnchor.Y - ((viewAnchor.Y - viewCenter.Y) / Zoom));
    }

    public void ZoomBy(PointD viewAnchor, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(factor));
        }

        SetZoomAt(viewAnchor, Zoom * factor);
    }

    public void PanByViewDelta(SizeD viewDelta)
    {
        if (!double.IsFinite(viewDelta.Width) || !double.IsFinite(viewDelta.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(viewDelta));
        }

        Center = new PointD(
            Center.X - (viewDelta.Width / Zoom),
            Center.Y - (viewDelta.Height / Zoom));
    }

    public void Fit(RectD documentBounds, double margin = 24)
    {
        if (documentBounds.IsEmpty || ViewWidth <= 0 || ViewHeight <= 0)
        {
            return;
        }

        if (!double.IsFinite(margin) || margin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(margin));
        }

        var usableWidth = Math.Max(1, ViewWidth - (2 * margin));
        var usableHeight = Math.Max(1, ViewHeight - (2 * margin));
        var fitZoom = Math.Min(
            usableWidth / documentBounds.Width,
            usableHeight / documentBounds.Height);

        Center = documentBounds.Center;
        SetZoom(fitZoom);
    }

    public void FitWidth(RectD documentBounds, double margin = 24)
    {
        if (documentBounds.IsEmpty || ViewWidth <= 0)
        {
            return;
        }

        if (!double.IsFinite(margin) || margin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(margin));
        }

        var usableWidth = Math.Max(1, ViewWidth - (2 * margin));
        Center = documentBounds.Center;
        SetZoom(usableWidth / documentBounds.Width);
    }

    public PointD DocumentToView(PointD documentPoint)
    {
        EnsureFinite(documentPoint);
        return new PointD(
            ((documentPoint.X - Center.X) * Zoom) + (ViewWidth / 2),
            ((documentPoint.Y - Center.Y) * Zoom) + (ViewHeight / 2));
    }

    public PointD ViewToDocument(PointD viewPoint)
    {
        EnsureFinite(viewPoint);
        return new PointD(
            ((viewPoint.X - (ViewWidth / 2)) / Zoom) + Center.X,
            ((viewPoint.Y - (ViewHeight / 2)) / Zoom) + Center.Y);
    }

    private static void EnsureFinite(PointD point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            throw new ArgumentOutOfRangeException(nameof(point));
        }
    }
}


