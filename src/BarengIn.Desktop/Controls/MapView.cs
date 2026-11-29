using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Controls;

public enum MapMarkerKind
{
    /// <summary>The rider's pickup point (passenger view) or the driver's own position (driver view).</summary>
    Me,
    Destination,
    Driver,
    Rider,
}

public sealed record MapMarker(double Lat, double Lon, MapMarkerKind Kind, string Label, string Caption = "");

/// <summary>
/// A small map that frames a set of markers. It draws OpenStreetMap tiles when the internet is reachable
/// (cached on disk) and otherwise a light schematic of the area around UGM with labelled landmarks,
/// so the screen never shows a blank box during a demo.
/// Drag to move around, scroll or use the + and - buttons to zoom, and drag the bar at the bottom to make it taller.
/// </summary>
public sealed class MapView : Control
{
    public static readonly StyledProperty<IReadOnlyList<MapMarker>?> MarkersProperty =
        AvaloniaProperty.Register<MapView, IReadOnlyList<MapMarker>?>(nameof(Markers));

    /// <summary>Radius in km of the "nearby" circle drawn around the Me marker (0 hides it).</summary>
    public static readonly StyledProperty<double> RadiusKmProperty =
        AvaloniaProperty.Register<MapView, double>(nameof(RadiusKm));

    /// <summary>Shows the grip at the bottom that lets people drag the map taller or shorter.</summary>
    public static readonly StyledProperty<bool> ResizableProperty =
        AvaloniaProperty.Register<MapView, bool>(nameof(Resizable), true);

    public const double MinMapHeight = 200;
    public const double MaxMapHeight = 720;
    private const double ButtonSize = 32;
    private const double GripHeight = 18;

    private double panX, panY;
    private int zoomOffset;
    private Point? dragFrom;
    private double? resizeFromHeight;
    private Point resizeFromPoint;

    /// <summary>Turned off by the headless test host, which has no network.</summary>
    public static bool TilesEnabled { get; set; } = true;

    public const string TileUrlTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    private static readonly (double Lat, double Lon) CampusCenter = (-7.7702, 110.3775);

    private static readonly HttpClient TileClient = CreateTileClient();
    private static readonly ConcurrentDictionary<string, Bitmap> Tiles = new();
    private static readonly ConcurrentDictionary<string, byte> Loading = new();
    private static int consecutiveFailures;
    private static DateTime pausedUntil = DateTime.MinValue;
    private static event Action? TileArrived;

    private static readonly IBrush Land = new SolidColorBrush(Color.Parse("#EEF3EF"));
    private static readonly IBrush CampusFill = new SolidColorBrush(Color.Parse("#D6EBDD"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#DDE6E0")), 1);
    private static readonly IPen RoadPen = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF")), 5, lineCap: PenLineCap.Round);
    private static readonly IPen RoadEdgePen = new Pen(new SolidColorBrush(Color.Parse("#D3DDD6")), 7, lineCap: PenLineCap.Round);
    private static readonly IBrush LandmarkBrush = new SolidColorBrush(Color.Parse("#9AABA1"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#6B7D73"));
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#14573B"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#228B5E"));
    private static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#C77700"));
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#1D352B"));
    private static readonly IBrush White = Brushes.White;
    private static readonly IBrush RadiusFill = new SolidColorBrush(Color.Parse("#228B5E"), 0.10);
    private static readonly IPen RadiusPen = new Pen(new SolidColorBrush(Color.Parse("#228B5E"), 0.55), 1.5, new DashStyle(new double[] { 4, 3 }, 0));
    private static readonly IPen RoutePen = new Pen(new SolidColorBrush(Color.Parse("#14573B"), 0.8), 3, new DashStyle(new double[] { 2, 2 }, 0), PenLineCap.Round);
    private static readonly IPen WhitePen = new Pen(Brushes.White, 2.5);
    private static readonly IBrush AreaDriverFill = new SolidColorBrush(Color.Parse("#14573B"), 0.14);
    private static readonly IBrush AreaRiderFill = new SolidColorBrush(Color.Parse("#C77700"), 0.14);
    private static readonly IPen AreaPen = new Pen(new SolidColorBrush(Color.Parse("#14573B"), 0.35), 1, new DashStyle(new double[] { 3, 3 }, 0));
    private static readonly Typeface Font = new("Inter");
    private static readonly Typeface BoldFont = new("Inter", FontStyle.Normal, FontWeight.Bold);

    // Jalan Kaliurang from Km 10 down to campus, built from the curated Jakal pickup points.
    private static readonly (double Lat, double Lon)[][] Roads =
    {
        new[] { (-7.7085, 110.4063), (-7.7172, 110.4015), (-7.7260, 110.3968), (-7.7348, 110.3914), (-7.7435, 110.3865), (-7.7485, 110.3834), (-7.7523, 110.3812), (-7.7575, 110.3820), (-7.7640, 110.3800) },
    };

    static MapView()
    {
        AffectsRender<MapView>(MarkersProperty, RadiusKmProperty, ResizableProperty);
    }

    public MapView()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    public bool Resizable
    {
        get => GetValue(ResizableProperty);
        set => SetValue(ResizableProperty, value);
    }

    /// <summary>How far the view has been dragged from the framed position, in screen pixels.</summary>
    public Point Pan => new(panX, panY);

    /// <summary>Zoom steps added by the user on top of the zoom that frames the markers.</summary>
    public int ZoomOffset => zoomOffset;

    public bool IsMovedByUser => panX != 0 || panY != 0 || zoomOffset != 0;

    public void PanBy(double dx, double dy)
    {
        panX -= dx;
        panY -= dy;
        InvalidateVisual();
    }

    public void ZoomIn() => ZoomBy(1);

    public void ZoomOut() => ZoomBy(-1);

    private void ZoomBy(int steps)
    {
        if (LastZoom == 0)
        {
            return; // not drawn yet
        }

        int baseZoom = LastZoom - zoomOffset;
        int target = Math.Clamp(LastZoom + steps, 11, 18);
        int applied = target - LastZoom;
        if (applied == 0)
        {
            return;
        }

        // Keep the same spot in the middle: pixel offsets double per zoom step.
        double factor = Math.Pow(2, applied);
        panX *= factor;
        panY *= factor;
        zoomOffset = target - baseZoom;
        LastZoom = target;
        InvalidateVisual();
    }

    /// <summary>Back to the view that frames every marker.</summary>
    public void ResetView()
    {
        panX = panY = 0;
        zoomOffset = 0;
        InvalidateVisual();
    }

    /// <summary>Sets the map's height within the allowed range (what the bottom grip does).</summary>
    public void ResizeTo(double height)
    {
        Height = Math.Clamp(height, MinMapHeight, MaxMapHeight);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkersProperty)
        {
            // New results: frame them again.
            panX = panY = 0;
            zoomOffset = 0;
        }
    }

    private Rect ZoomInButton => new(Bounds.Width - ButtonSize - 10, 10, ButtonSize, ButtonSize);
    private Rect ZoomOutButton => new(Bounds.Width - ButtonSize - 10, 10 + ButtonSize, ButtonSize, ButtonSize);
    private Rect RecenterButton => new(Bounds.Width - ButtonSize - 10, 18 + ButtonSize * 2, ButtonSize, ButtonSize);
    private Rect GripArea => new(0, Bounds.Height - GripHeight, Bounds.Width, GripHeight);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Point p = e.GetPosition(this);
        if (ZoomInButton.Contains(p))
        {
            ZoomIn();
        }
        else if (ZoomOutButton.Contains(p))
        {
            ZoomOut();
        }
        else if (IsMovedByUser && RecenterButton.Contains(p))
        {
            ResetView();
        }
        else if (Resizable && GripArea.Contains(p))
        {
            resizeFromHeight = Bounds.Height;
            resizeFromPoint = e.GetPosition(null);
            e.Pointer.Capture(this);
        }
        else
        {
            dragFrom = p;
            e.Pointer.Capture(this);
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (resizeFromHeight is { } startHeight)
        {
            ResizeTo(startHeight + e.GetPosition(null).Y - resizeFromPoint.Y);
            e.Handled = true;
            return;
        }

        if (dragFrom is { } from)
        {
            Point p = e.GetPosition(this);
            PanBy(p.X - from.X, p.Y - from.Y);
            dragFrom = p;
            e.Handled = true;
            return;
        }

        Point at = e.GetPosition(this);
        Cursor = new Cursor(Resizable && GripArea.Contains(at) ? StandardCursorType.SizeNorthSouth
            : ZoomInButton.Contains(at) || ZoomOutButton.Contains(at) || (IsMovedByUser && RecenterButton.Contains(at)) ? StandardCursorType.Hand
            : StandardCursorType.SizeAll);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragFrom = null;
        resizeFromHeight = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        dragFrom = null;
        resizeFromHeight = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y > 0)
        {
            ZoomIn();
        }
        else if (e.Delta.Y < 0)
        {
            ZoomOut();
        }

        e.Handled = true;
    }

    public IReadOnlyList<MapMarker>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public double RadiusKm
    {
        get => GetValue(RadiusKmProperty);
        set => SetValue(RadiusKmProperty, value);
    }

    /// <summary>The zoom level used by the last render (for tests).</summary>
    public int LastZoom { get; private set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TileArrived += OnTileArrived;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TileArrived -= OnTileArrived;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTileArrived() => Dispatcher.UIThread.Post(InvalidateVisual);

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var markers = Markers ?? Array.Empty<MapMarker>();
        var me = markers.FirstOrDefault(m => m.Kind == MapMarkerKind.Me);
        var framing = markers.Select(m => (m.Lat, m.Lon)).ToList();
        if (me is not null && framing.Count == 1)
        {
            // Alone on the map: show about a kilometre around the rider.
            framing.Add((me.Lat + 0.006, me.Lon + 0.006));
            framing.Add((me.Lat - 0.006, me.Lon - 0.006));
        }

        int fitZoom = framing.Count == 0 ? 15 : GeoMath.FitZoom(framing, w, h, minZoom: 12, maxZoom: 16, padding: 60);
        int zoom = Math.Clamp(fitZoom + zoomOffset, 11, 18);
        LastZoom = zoom;
        double cx, cy;
        if (framing.Count == 0)
        {
            cx = GeoMath.LonToPixelX(CampusCenter.Lon, zoom);
            cy = GeoMath.LatToPixelY(CampusCenter.Lat, zoom);
        }
        else
        {
            cx = (framing.Min(p => GeoMath.LonToPixelX(p.Lon, zoom)) + framing.Max(p => GeoMath.LonToPixelX(p.Lon, zoom))) / 2;
            cy = (framing.Min(p => GeoMath.LatToPixelY(p.Lat, zoom)) + framing.Max(p => GeoMath.LatToPixelY(p.Lat, zoom))) / 2;
        }

        cx += panX;
        cy += panY;

        double originX = cx - w / 2, originY = cy - h / 2;
        Point ToScreen(double lat, double lon) =>
            new(GeoMath.LonToPixelX(lon, zoom) - originX, GeoMath.LatToPixelY(lat, zoom) - originY);

        using (context.PushClip(new Rect(0, 0, w, h)))
        {
            context.FillRectangle(Land, new Rect(0, 0, w, h));
            // Landmark labels stay clear of markers and the labels drawn next to them.
            var avoid = markers.Select(m =>
            {
                Point p = ToScreen(m.Lat, m.Lon);
                return new Rect(p.X - 70, p.Y - 50, 140, 80);
            }).ToList();
            DrawSchematic(context, zoom, originX, originY, w, h, ToScreen, avoid);
            bool google = DrawGoogleStatic(context, zoom, cx, cy, w, h);
            bool anyTile = google || DrawTiles(context, zoom, originX, originY, w, h);

            if (me is not null && RadiusKm > 0)
            {
                double metersPerPixel = 156543.03392 * Math.Cos(me.Lat * Math.PI / 180) / Math.Pow(2, zoom);
                double r = RadiusKm * 1000 / metersPerPixel;
                context.DrawEllipse(RadiusFill, RadiusPen, ToScreen(me.Lat, me.Lon), r, r);
            }

            var dest = markers.FirstOrDefault(m => m.Kind == MapMarkerKind.Destination);
            if (me is not null && dest is not null)
            {
                context.DrawLine(RoutePen, ToScreen(me.Lat, me.Lon), ToScreen(dest.Lat, dest.Lon));
            }

            // Drivers and riders first, then destination and Me on top.
            var ordered = markers.OrderBy(m => m.Kind switch
            {
                MapMarkerKind.Driver or MapMarkerKind.Rider => 0,
                MapMarkerKind.Destination => 1,
                _ => 2,
            }).ToList();
            // Other people are shown as a rough area (about 550 m across), never an exact spot.
            double areaMetersPerPixel = 156543.03392 * Math.Cos(GeoMath.PixelYToLat(cy, zoom) * Math.PI / 180) / Math.Pow(2, zoom);
            double areaRadius = Math.Max(16, 280 / areaMetersPerPixel);
            foreach (var m in ordered.Where(m => m.Kind is MapMarkerKind.Driver or MapMarkerKind.Rider))
            {
                var fill = m.Kind == MapMarkerKind.Driver ? AreaDriverFill : AreaRiderFill;
                context.DrawEllipse(fill, AreaPen, ToScreen(m.Lat, m.Lon), areaRadius, areaRadius);
            }

            foreach (var m in ordered)
            {
                DrawMarker(context, m, ToScreen(m.Lat, m.Lon));
            }

            // Labels last, Me and destination first so they always get a spot; skip a label that would overlap.
            var taken = ordered
                .Where(m => m.Kind is MapMarkerKind.Me or MapMarkerKind.Destination)
                .Select(m => MarkerBounds(m, ToScreen(m.Lat, m.Lon)))
                .ToList();
            foreach (var m in Enumerable.Reverse(ordered))
            {
                DrawCallout(context, m, ToScreen(m.Lat, m.Lon), taken, w, h);
            }

            string credit = google ? "Map data © Google" : anyTile ? "© OpenStreetMap contributors" : "Offline map · positions approximate";
            var ft = Text(credit, 10, LabelBrush);
            double creditBottom = Resizable ? h - GripHeight : h;
            var box = new Rect(w - ft.Width - 12, creditBottom - ft.Height - 6, ft.Width + 8, ft.Height + 2);
            context.FillRectangle(new SolidColorBrush(Colors.White, 0.8), box);
            context.DrawText(ft, new Point(box.X + 4, box.Y + 1));

            DrawControls(context, w, h);
        }
    }

    private static readonly IPen ControlPen = new Pen(new SolidColorBrush(Color.Parse("#D3DDD6")), 1);
    private static readonly IPen GlyphPen = new Pen(new SolidColorBrush(Color.Parse("#1D352B")), 2, lineCap: PenLineCap.Round);
    private static readonly IPen GripPen = new Pen(new SolidColorBrush(Color.Parse("#6B7D73")), 2.5, lineCap: PenLineCap.Round);

    /// <summary>Zoom buttons, a recenter button once the view has moved, and the resize grip.</summary>
    private void DrawControls(DrawingContext context, double w, double h)
    {
        var zin = ZoomInButton;
        var zout = ZoomOutButton;
        context.DrawRectangle(White, ControlPen, new Rect(zin.X, zin.Y, zin.Width, zin.Height * 2), 8, 8);
        context.DrawLine(ControlPen, new Point(zin.X + 6, zin.Bottom), new Point(zin.Right - 6, zin.Bottom));
        context.DrawLine(GlyphPen, new Point(zin.Center.X - 6, zin.Center.Y), new Point(zin.Center.X + 6, zin.Center.Y));
        context.DrawLine(GlyphPen, new Point(zin.Center.X, zin.Center.Y - 6), new Point(zin.Center.X, zin.Center.Y + 6));
        context.DrawLine(GlyphPen, new Point(zout.Center.X - 6, zout.Center.Y), new Point(zout.Center.X + 6, zout.Center.Y));

        if (IsMovedByUser)
        {
            var rc = RecenterButton;
            context.DrawRectangle(White, ControlPen, rc, 8, 8);
            context.DrawEllipse(null, GlyphPen, rc.Center, 6, 6);
            context.DrawEllipse(Ink, null, rc.Center, 2, 2);
        }

        if (Resizable)
        {
            var grip = GripArea;
            context.FillRectangle(new SolidColorBrush(Colors.White, 0.75), new Rect(w / 2 - 26, grip.Y + 4, 52, 10), 5);
            context.DrawLine(GripPen, new Point(w / 2 - 14, grip.Y + 9), new Point(w / 2 + 14, grip.Y + 9));
        }
    }

    private static void DrawSchematic(DrawingContext context, int zoom, double originX, double originY, double w, double h, Func<double, double, Point> toScreen, List<Rect> avoid)
    {
        // Light grid every 500 m-ish, so the map reads as a map even without tiles.
        double step = 128;
        for (double x = -(originX % step); x < w; x += step)
        {
            context.DrawLine(GridPen, new Point(x, 0), new Point(x, h));
        }

        for (double y = -(originY % step); y < h; y += step)
        {
            context.DrawLine(GridPen, new Point(0, y), new Point(w, y));
        }

        // UGM campus block.
        Point a = toScreen(-7.7640, 110.3695), b = toScreen(-7.7755, 110.3860);
        var campus = new Rect(a, b);
        context.DrawRectangle(CampusFill, null, campus, 14, 14);

        foreach (var road in Roads)
        {
            for (int i = 1; i < road.Length; i++)
            {
                context.DrawLine(RoadEdgePen, toScreen(road[i - 1].Lat, road[i - 1].Lon), toScreen(road[i].Lat, road[i].Lon));
            }
        }

        foreach (var road in Roads)
        {
            for (int i = 1; i < road.Length; i++)
            {
                context.DrawLine(RoadPen, toScreen(road[i - 1].Lat, road[i - 1].Lon), toScreen(road[i].Lat, road[i].Lon));
            }
        }

        var campusLabel = new FormattedText("UGM campus", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, BoldFont, 12, Accent);
        var campusLabelAt = new Point(campus.Center.X - campusLabel.Width / 2, campus.Bottom - campusLabel.Height - 8);
        context.DrawText(campusLabel, campusLabelAt);

        var taken = new List<Rect>(avoid) { new Rect(campusLabelAt, new Size(campusLabel.Width, campusLabel.Height)) };
        foreach (var place in RouteApiService.Landmarks)
        {
            Point p = toScreen(place.Lat, place.Lon);
            if (p.X < -20 || p.Y < -20 || p.X > w + 20 || p.Y > h + 20)
            {
                continue;
            }

            context.DrawEllipse(LandmarkBrush, null, p, 2.5, 2.5);
            string name = place.Title.Split(" (")[0];
            var ft = Text(name, 10.5, LabelBrush);
            var rect = new Rect(p.X + 5, p.Y - ft.Height / 2, ft.Width, ft.Height);
            if (zoom >= 13 && !taken.Any(t => t.Intersects(rect.Inflate(2))))
            {
                taken.Add(rect);
                context.DrawText(ft, rect.TopLeft);
            }
        }
    }

    private static bool DrawTiles(DrawingContext context, int zoom, double originX, double originY, double w, double h)
    {
        bool any = false;
        int n = 1 << zoom;
        int x0 = (int)Math.Floor(originX / GeoMath.TileSize), x1 = (int)Math.Floor((originX + w) / GeoMath.TileSize);
        int y0 = (int)Math.Floor(originY / GeoMath.TileSize), y1 = (int)Math.Floor((originY + h) / GeoMath.TileSize);
        for (int tx = x0; tx <= x1; tx++)
        {
            for (int ty = y0; ty <= y1; ty++)
            {
                if (ty < 0 || ty >= n)
                {
                    continue;
                }

                int wrappedX = ((tx % n) + n) % n;
                string key = $"{zoom}/{wrappedX}/{ty}";
                if (Tiles.TryGetValue(key, out var bmp))
                {
                    var dest = new Rect(tx * GeoMath.TileSize - originX, ty * GeoMath.TileSize - originY, GeoMath.TileSize, GeoMath.TileSize);
                    context.DrawImage(bmp, new Rect(bmp.Size), dest);
                    any = true;
                }
                else
                {
                    RequestTile(zoom, wrappedX, ty, key);
                }
            }
        }

        return any;
    }

    /// <summary>
    /// With a Google Maps key, draws one Static Maps image centred on the view (same Web Mercator
    /// projection and zoom as the tiles, so markers line up). Returns false until it has loaded,
    /// and the OpenStreetMap tiles show meanwhile.
    /// </summary>
    private static bool DrawGoogleStatic(DrawingContext context, int zoom, double cx, double cy, double w, double h)
    {
        string? apiKey = RouteApiService.GoogleMapsEnabled ? AppDb.GoogleMapsKey : null;
        if (!TilesEnabled || string.IsNullOrWhiteSpace(apiKey))
        {
            return false;
        }

        // Snap the centre to a 64 px grid and ask for a bit extra, so dragging reuses the same image.
        double scx = Math.Round(cx / 64) * 64, scy = Math.Round(cy / 64) * 64;
        int sw = (int)Math.Clamp(Math.Ceiling(w) + 64, 1, 640);
        int sh = (int)Math.Clamp(Math.Ceiling(h) + 64, 1, 640);
        double lat = GeoMath.PixelYToLat(scy, zoom);
        double lon = GeoMath.PixelXToLon(scx, zoom);
        string center = lat.ToString("0.000000", CultureInfo.InvariantCulture) + "," + lon.ToString("0.000000", CultureInfo.InvariantCulture);
        string cacheKey = $"g/{center}/{zoom}/{sw}x{sh}";
        if (Tiles.TryGetValue(cacheKey, out var bmp))
        {
            context.DrawImage(bmp, new Rect(bmp.Size), new Rect(w / 2 + (scx - cx) - sw / 2.0, h / 2 + (scy - cy) - sh / 2.0, sw, sh));
            return true;
        }

        if (DateTime.UtcNow >= pausedUntil && Loading.TryAdd(cacheKey, 0))
        {
            string url = "https://maps.googleapis.com/maps/api/staticmap?center=" + center
                + "&zoom=" + zoom.ToString(CultureInfo.InvariantCulture)
                + "&size=" + sw + "x" + sh + "&scale=2&style=feature:poi.business%7Cvisibility:off"
                + "&key=" + Uri.EscapeDataString(apiKey);
            _ = Task.Run(async () =>
            {
                try
                {
                    byte[] bytes = await TileClient.GetByteArrayAsync(url);
                    using var ms = new MemoryStream(bytes);
                    Tiles[cacheKey] = new Bitmap(ms);
                    TileArrived?.Invoke();
                }
                catch
                {
                    pausedUntil = DateTime.UtcNow.AddMinutes(1);
                }
                finally
                {
                    Loading.TryRemove(cacheKey, out _);
                }
            });
        }

        return false;
    }

    private static void RequestTile(int z, int x, int y, string key)
    {
        if (!TilesEnabled || DateTime.UtcNow < pausedUntil || !Loading.TryAdd(key, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                string cacheFile = Path.Combine(CacheDir(), z.ToString(CultureInfo.InvariantCulture), x.ToString(CultureInfo.InvariantCulture), y + ".png");
                byte[] bytes;
                if (File.Exists(cacheFile) && File.GetLastWriteTimeUtc(cacheFile) > DateTime.UtcNow.AddDays(-30))
                {
                    bytes = await File.ReadAllBytesAsync(cacheFile);
                }
                else
                {
                    string url = TileUrlTemplate.Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
                        .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
                        .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));
                    bytes = await TileClient.GetByteArrayAsync(url);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                        await File.WriteAllBytesAsync(cacheFile, bytes);
                    }
                    catch
                    {
                        // Caching is best effort.
                    }
                }

                using var ms = new MemoryStream(bytes);
                Tiles[key] = new Bitmap(ms);
                Interlocked.Exchange(ref consecutiveFailures, 0);
                TileArrived?.Invoke();
            }
            catch
            {
                // Offline or blocked: after a few misses stop asking for a minute and keep the schematic.
                if (Interlocked.Increment(ref consecutiveFailures) >= 4)
                {
                    pausedUntil = DateTime.UtcNow.AddMinutes(1);
                    Interlocked.Exchange(ref consecutiveFailures, 0);
                }
            }
            finally
            {
                Loading.TryRemove(key, out _);
            }
        });
    }

    private static string CacheDir()
    {
        string? overrideDir = Environment.GetEnvironmentVariable("BARENGIN_TILE_DIR");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? overrideDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarengIn", "tiles");
    }

    private static HttpClient CreateTileClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(RouteApiService.DefaultUserAgent);
        return client;
    }

    private static FormattedText Text(string text, double size, IBrush brush, bool bold = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? BoldFont : Font, size, brush);

    private static void DrawMarker(DrawingContext context, MapMarker m, Point p)
    {
        switch (m.Kind)
        {
            case MapMarkerKind.Me:
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#228B5E"), 0.25), null, p, 17, 17);
                context.DrawEllipse(Accent, WhitePen, p, 9, 9);
                break;

            case MapMarkerKind.Destination:
            {
                // Pin: circle with a point.
                var tip = p;
                var head = new Point(p.X, p.Y - 20);
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(tip, true);
                    g.LineTo(new Point(head.X - 8, head.Y + 4));
                    g.LineTo(new Point(head.X + 8, head.Y + 4));
                    g.EndFigure(true);
                }

                context.DrawGeometry(Green, null, geo);
                context.DrawEllipse(Green, WhitePen, head, 10, 10);
                context.DrawEllipse(White, null, head, 3.5, 3.5);
                break;
            }

            default:
            {
                IBrush fill = m.Kind == MapMarkerKind.Driver ? Green : Amber;
                context.DrawEllipse(fill, WhitePen, p, 13, 13);
                var initials = Text(Logic.Display.Initials(m.Label), 10, White, bold: true);
                context.DrawText(initials, new Point(p.X - initials.Width / 2, p.Y - initials.Height / 2));
                break;
            }
        }
    }

    private static Rect MarkerBounds(MapMarker m, Point p) => m.Kind switch
    {
        MapMarkerKind.Me => new Rect(p.X - 10, p.Y - 10, 20, 20),
        MapMarkerKind.Destination => new Rect(p.X - 10, p.Y - 31, 20, 31),
        _ => new Rect(p.X - 14, p.Y - 14, 28, 28),
    };

    private static void DrawCallout(DrawingContext context, MapMarker m, Point p, List<Rect> taken, double w, double h)
    {
        string title = m.Kind is MapMarkerKind.Driver or MapMarkerKind.Rider ? m.Label.Split(' ')[0] : m.Label;
        string text = string.IsNullOrWhiteSpace(m.Caption) ? title : title + " · " + m.Caption;
        IBrush accent = m.Kind switch
        {
            MapMarkerKind.Me => Accent,
            MapMarkerKind.Rider => Amber,
            _ => Green,
        };
        bool bold = m.Kind is MapMarkerKind.Me or MapMarkerKind.Destination;
        var ft = Text(text, 10.5, Ink, bold);
        double bw = ft.Width + 12, bh = ft.Height + 6;
        var mark = MarkerBounds(m, p);

        var candidates = new[]
        {
            new Rect(p.X - bw / 2, mark.Top - bh - 3, bw, bh),     // above
            new Rect(p.X - bw / 2, mark.Bottom + 3, bw, bh),       // below
            new Rect(mark.Right + 4, p.Y - bh / 2, bw, bh),        // right
            new Rect(mark.Left - bw - 4, p.Y - bh / 2, bw, bh),    // left
        };

        foreach (var rect in candidates)
        {
            bool inside = rect.X >= 2 && rect.Y >= 2 && rect.Right <= w - 2 && rect.Bottom <= h - 2;
            if (!inside || taken.Any(t => t.Intersects(rect)))
            {
                continue;
            }

            taken.Add(rect);
            context.DrawRectangle(White, new Pen(accent, bold ? 1.5 : 1), rect, 6, 6);
            context.DrawText(ft, new Point(rect.X + 6, rect.Y + 3));
            return;
        }
    }
}
