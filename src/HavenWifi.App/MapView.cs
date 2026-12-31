using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HavenWifi.Core;

namespace HavenWifi.App;

public sealed record MapMarker(Pt Pos, string Title, string? Detail, string? StationId, IReadOnlyList<string> Bssids, bool Estimated, Color Fill)
{
    /// <summary>Stays the same when the map is redrawn, also for access points that are not marked.</summary>
    public string Key => StationId ?? Bssids.FirstOrDefault() ?? Title;
}
public sealed record MapDot(Pt Pos, bool Point, string Id);
/// <summary>Coloured squares over the map; Pixels is BGRA, bottom row last.</summary>
public sealed record MapHeat(Pt Origin, double CellSize, int Cols, int Rows, uint[] Pixels);
public sealed record MapGap(Pt Pos, string Text);

/// <summary>Everything drawn on top of the base map.</summary>
public sealed record MapOverlay(MapHeat? Heat, IReadOnlyList<MapDot> Dots, IReadOnlyList<MapMarker> Markers, IReadOnlyList<MapGap> Gaps)
{
    public static readonly MapOverlay Empty = new(null, [], [], []);
}

/// <summary>Offline map with panning and zooming. World units are metres.</summary>
public sealed class MapView : FrameworkElement
{
    private HarbourMap? _map;
    private Drawing? _base;
    private BitmapSource[]? _photo;
    private MapOverlay _overlay = MapOverlay.Empty;
    private BitmapSource? _heat;
    private Pt? _gps;
    private double _gpsAccuracy, _scale = 1;
    private Pt _center;
    private bool _usePhoto, _fitted;
    private Point? _drag;
    private Point _pressed;
    private bool _moved;
    private readonly List<(MapMarker Marker, Rect Box)> _labels = [];
    private HashSet<string> _selected = [];
    private string? _open;

    public bool Follow { get; set; }
    /// <summary>Raised when the user drags the map, so following can be switched off.</summary>
    public event Action? Dragged;
    /// <summary>Raised for a click that was not a drag, with the station and the measurements at that spot (nearest first).</summary>
    public event Action<MapMarker?, IReadOnlyList<string>>? Clicked;

    /// <summary>Marks what is selected; open is the one of which the details are shown.</summary>
    public void SetSelection(IEnumerable<string> keys, string? open) { _selected = [.. keys]; _open = open; InvalidateVisual(); }

    public MapView() { ClipToBounds = true; Focusable = true; }

    public void Load(HarbourMap map, BitmapSource[] photo)
    {
        _map = map; _photo = photo; _base = BuildBase(map);
        FitArea();
    }

    public bool UsePhoto { set { _usePhoto = value; InvalidateVisual(); } }

    public MapOverlay Overlay
    {
        set
        {
            _overlay = value;
            _heat = null;
            if (value.Heat is { } h)
            {
                _heat = BitmapSource.Create(h.Cols, h.Rows, 96, 96, PixelFormats.Bgra32, null, h.Pixels, h.Cols * 4);
                _heat.Freeze();
            }
            InvalidateVisual();
        }
    }

    public void SetGps(Pt? pos, double accuracy)
    {
        _gps = pos; _gpsAccuracy = accuracy;
        if (Follow && pos is { } p) _center = p;
        InvalidateVisual();
    }

    public void FitArea()
    {
        if (_map is null) return;
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
        if (!(w > 0) || !(h > 0)) { _fitted = false; return; }
        double x0 = _map.SurveyArea.Min(p => p.X), x1 = _map.SurveyArea.Max(p => p.X), y0 = _map.SurveyArea.Min(p => p.Y), y1 = _map.SurveyArea.Max(p => p.Y);
        _scale = Math.Min(w / (x1 - x0), h / (y1 - y0)) * .94;
        _center = new((x0 + x1) / 2, (y0 + y1) / 2);
        _fitted = true;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (!_fitted) FitArea();
    }

    public Pt ToWorld(Point p) => new(_center.X + (p.X - ActualWidth / 2) / _scale, _center.Y - (p.Y - ActualHeight / 2) / _scale);
    private Point ToScreen(Pt p) => new(ActualWidth / 2 + (p.X - _center.X) * _scale, ActualHeight / 2 - (p.Y - _center.Y) * _scale);

    /// <summary>The station whose symbol or name is at this point.</summary>
    public MapMarker? MarkerAt(Point p) => _overlay.Markers.Select(m => (M: m, D: (ToScreen(m.Pos) - p).Length)).Where(x => x.D < 18).OrderBy(x => x.D).FirstOrDefault().M
        ?? _labels.LastOrDefault(l => l.Box.Contains(p)).Marker;
    public string? StationAt(Point p) => MarkerAt(p)?.StationId;
    public IReadOnlyList<string> MeasurementsAt(Point p) =>
        [.. _overlay.Dots.Select(d => (d.Id, D: (ToScreen(d.Pos) - p).Length)).Where(x => x.D < 12).OrderBy(x => x.D).Select(x => x.Id)];

    // ---- mouse ----

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var at = e.GetPosition(this);
        var before = ToWorld(at);
        _scale = Math.Clamp(_scale * Math.Pow(1.2, e.Delta / 120.0), .4, 25);
        var after = ToWorld(at);
        if (!Follow) _center = new(_center.X + before.X - after.X, _center.Y + before.Y - after.Y);
        InvalidateVisual();
    }

    public void Zoom(double factor) { _scale = Math.Clamp(_scale * factor, .4, 25); InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); _drag = _pressed = e.GetPosition(this); _moved = false; CaptureMouse(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var click = _drag is not null && !_moved;
        _drag = null;
        ReleaseMouseCapture();
        if (click) Clicked?.Invoke(MarkerAt(_pressed), MeasurementsAt(_pressed));
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var to = e.GetPosition(this);
        if (_drag is not { } from || e.LeftButton != MouseButtonState.Pressed)
        {
            Cursor = MarkerAt(to) is not null || MeasurementsAt(to).Count > 0 ? Cursors.Hand : null;
            return;
        }
        // A hand is not perfectly still while clicking, so only a clear movement counts as dragging.
        if (!_moved && (to - _pressed).Length < 5) return;
        _moved = true;
        _center = new(_center.X - (to.X - from.X) / _scale, _center.Y + (to.Y - from.Y) / _scale);
        _drag = to;
        Dragged?.Invoke();
        InvalidateVisual();
    }

    // ---- drawing ----

    private static SolidColorBrush B(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    private static Pen P(Brush b, double w, bool dash = false)
    {
        var p = new Pen(b, w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash) p.DashStyle = DashStyles.Dash;
        p.Freeze(); return p;
    }

    private static readonly Brush Land = B("#F1EFE9"), Water = B("#D5DEE4"), Green = B("#E0E8D6"), Building = B("#CFC8BE"), Ink = B("#1F2A33"),
        Halo = B("#E8FFFFFF"), GpsBlue = B("#1565C0"), DotFill = B("#263238"), Warn = B("#B3261E"), Picked = B("#FFC400");
    private static readonly Pen GpsRing = P(B("#1565C0"), 1.5), WhitePen = P(Brushes.White, 2), InkPen = P(Ink, 1.5),
        EstimatedPen = P(Ink, 1.5, true), WarnPen = P(Warn, 2, true), DotPen = P(Brushes.White, .8),
        PickedPen = P(Picked, 3), PickedEdge = P(Ink, 5);
    private static readonly Typeface Face = new("Segoe UI"), Bold = new(new("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static Geometry Shape(IReadOnlyList<Pt> pts, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new(pts[0].X, pts[0].Y), closed, closed);
            c.PolyLineTo([.. pts.Skip(1).Select(p => new Point(p.X, p.Y))], true, true);
        }
        g.Freeze();
        return g;
    }

    private static Drawing BuildBase(HarbourMap map)
    {
        var d = new DrawingGroup();
        using (var c = d.Open())
        {
            c.PushClip(new RectangleGeometry(new Rect(new Point(map.Min.X, map.Min.Y), new Point(map.Max.X, map.Max.Y))));
            c.DrawRectangle(Land, null, new Rect(new Point(map.Min.X, map.Min.Y), new Point(map.Max.X, map.Max.Y)));
            Pen road = P(B("#FFFFFF"), 5), path = P(B("#FFFFFF"), 1.6), pier = P(B("#8D8175"), 2), edge = P(B("#B7AFA4"), .4);
            foreach (var s in map.Shapes)
            {
                var g = Shape(s.Points, s.Closed);
                switch (s.Kind)
                {
                    case "water": c.DrawGeometry(Water, null, g); break;
                    case "land": c.DrawGeometry(Land, null, g); break;
                    case "green": c.DrawGeometry(Green, null, g); break;
                    case "building": c.DrawGeometry(Building, edge, g); break;
                    case "road": c.DrawGeometry(null, road, g); break;
                    case "path": c.DrawGeometry(null, path, g); break;
                    case "pier": c.DrawGeometry(s.Closed ? pier.Brush : null, s.Closed ? null : pier, g); break;
                }
            }
        }
        d.Freeze();
        return d;
    }

    private FormattedText Text(string s, double size, Brush brush, Typeface? face = null) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static void Label(DrawingContext c, FormattedText t, Point at)
    {
        c.DrawRoundedRectangle(Halo, null, new Rect(at.X - 4, at.Y - 1, t.Width + 8, t.Height + 2), 3, 3);
        c.DrawText(t, at);
    }

    protected override void OnRender(DrawingContext c)
    {
        c.DrawRectangle(Land, null, new Rect(RenderSize));
        if (_map is null || _base is null) return;
        var m = new MatrixTransform(_scale, 0, 0, -_scale, ActualWidth / 2 - _center.X * _scale, ActualHeight / 2 + _center.Y * _scale);
        if (_usePhoto && _photo is not null)
        {
            Point tl = ToScreen(new(_map.Min.X, _map.Max.Y)), br = ToScreen(new(_map.Max.X, _map.Min.Y));
            double w = (br.X - tl.X) / 2, h = (br.Y - tl.Y) / 2;
            for (int i = 0; i < 4; i++) c.DrawImage(_photo[i], new Rect(tl.X + i % 2 * w, tl.Y + i / 2 * h, w + .5, h + .5));
        }
        else { c.PushTransform(m); c.DrawDrawing(_base); c.Pop(); }

        if (_overlay.Heat is { } heat && _heat is not null)
        {
            var tl = ToScreen(new(heat.Origin.X, heat.Origin.Y + heat.Rows * heat.CellSize));
            c.PushOpacity(_usePhoto ? .6 : .72);
            c.DrawImage(_heat, new Rect(tl, new Size(heat.Cols * heat.CellSize * _scale, heat.Rows * heat.CellSize * _scale)));
            c.Pop();
            // Redraw the jetties over the colours so you can still see where you are.
            if (!_usePhoto)
            {
                c.PushTransform(m);
                var pier = P(B("#9A6B6259"), 1.2);
                foreach (var s in _map.Shapes) if (s.Kind == "pier") c.DrawGeometry(null, pier, Shape(s.Points, s.Closed));
                c.Pop();
            }
        }

        if (_scale > .8)
            foreach (var s in _map.Shapes)
                if (s is { Kind: "pier", Name: { Length: < 6 } name })
                {
                    // Name each jetty at its water end: the end furthest from the quay in the south.
                    var tip = s.Points.MaxBy(p => p.Y);
                    var t = Text(name, 12, Ink, Bold);
                    var at = ToScreen(tip);
                    Label(c, t, new(at.X - t.Width / 2, at.Y - t.Height - 4));
                }

        foreach (var d in _overlay.Dots) c.DrawEllipse(DotFill, DotPen, ToScreen(d.Pos), d.Point ? 4.5 : 2, d.Point ? 4.5 : 2);

        foreach (var d in _overlay.Dots)
            if (d.Id == _open) Ring(c, ToScreen(d.Pos), 9);
            else if (_selected.Contains(d.Id)) c.DrawEllipse(Picked, InkPen, ToScreen(d.Pos), d.Point ? 5 : 3.5, d.Point ? 5 : 3.5);

        foreach (var g in _overlay.Gaps)
        {
            var at = ToScreen(g.Pos);
            c.DrawEllipse(null, WarnPen, at, 14, 14);
            var t = Text(g.Text, 11, Warn, Bold);
            Label(c, t, new(at.X - t.Width / 2, at.Y + 16));
        }

        DrawMarkers(c);

        if (_gps is { } pos)
        {
            var at = ToScreen(pos);
            var r = Math.Max(10, _gpsAccuracy * _scale);
            c.PushOpacity(.18); c.DrawEllipse(GpsBlue, null, at, r, r); c.Pop();
            c.DrawEllipse(null, GpsRing, at, r, r);
            c.DrawEllipse(GpsBlue, WhitePen, at, 7, 7);
        }

        DrawScaleBar(c);
        var credit = Text((_usePhoto ? "Aerial photo: PDOK / Beeldmateriaal Nederland (CC BY 4.0). " : "") + _map.Attribution, 10, Ink);
        Label(c, credit, new(ActualWidth - credit.Width - 8, ActualHeight - credit.Height - 4));
    }

    private static void Ring(DrawingContext c, Point at, double r) { c.DrawEllipse(null, PickedEdge, at, r, r); c.DrawEllipse(null, PickedPen, at, r, r); }

    private void DrawMarkers(DrawingContext c)
    {
        _labels.Clear();
        var used = new List<Rect>();
        foreach (var k in _overlay.Markers) { var p = ToScreen(k.Pos); used.Add(new(p.X - 9, p.Y - 9, 18, 18)); }
        foreach (var k in _overlay.Markers)
        {
            var at = ToScreen(k.Pos);
            var fill = new SolidColorBrush(k.Fill); fill.Freeze();
            if (k.Key == _open) Ring(c, at, 13);
            c.DrawEllipse(fill, k.Estimated ? EstimatedPen : InkPen, at, 9, 9);
            var white = P(k.Estimated ? Ink : Brushes.White, 1.6);
            // Small mast symbol
            c.DrawLine(white, new(at.X, at.Y - 1), new(at.X, at.Y + 5));
            c.DrawEllipse(white.Brush, null, new(at.X, at.Y - 2), 1.8, 1.8);

            var title = Text(k.Title, 12, Ink, Bold);
            var detail = k.Detail is null ? null : Text(k.Detail, 12, Ink);
            var size = new Size(Math.Max(title.Width, detail?.Width ?? 0) + 8, title.Height + (detail?.Height ?? 0) + 2);
            // Try right, left, above and below, and take the first spot that hides nothing.
            Rect[] spots = [new(new(at.X + 12, at.Y - size.Height / 2), size), new(new(at.X - 12 - size.Width, at.Y - size.Height / 2), size),
                new(new(at.X - size.Width / 2, at.Y - 12 - size.Height), size), new(new(at.X - size.Width / 2, at.Y + 12), size)];
            var box = spots.FirstOrDefault(s => !used.Any(u => u.IntersectsWith(s)) && s.Left >= 0 && s.Right <= ActualWidth, spots[0]);
            used.Add(box);
            _labels.Add((k, box));
            c.DrawRoundedRectangle(Halo, null, box, 3, 3);
            c.DrawText(title, new(box.X + 4, box.Y + 1));
            if (detail is not null) c.DrawText(detail, new(box.X + 4, box.Y + 1 + title.Height));
        }
    }

    private void DrawScaleBar(DrawingContext c)
    {
        var metres = new[] { 5, 10, 20, 50, 100, 200, 500 }.LastOrDefault(v => v * _scale <= 140, 5);
        double w = metres * _scale, y = ActualHeight - 12;
        var t = Text($"{metres} m", 11, Ink);
        c.DrawRoundedRectangle(Halo, null, new Rect(8, y - 20, w + 12, 28), 3, 3);
        c.DrawLine(InkPen, new(14, y), new(14 + w, y));
        c.DrawText(t, new(14 + (w - t.Width) / 2, y - 17));
    }

    /// <summary>Renders to a PNG file without needing a window on screen.</summary>
    public static void SavePng(string file, HarbourMap map, BitmapSource[] photo, bool usePhoto, MapOverlay overlay, string title, IEnumerable<(Color, string)> legend)
    {
        const int w = 1500, h = 1500;
        var v = new MapView { Width = w, Height = h };
        v.Measure(new(w, h)); v.Arrange(new(0, 0, w, h));
        v.Load(map, photo); v._usePhoto = usePhoto; v.Overlay = overlay;
        v.InvalidateVisual(); v.UpdateLayout();
        var top = new DrawingVisual();
        using (var c = top.RenderOpen())
        {
            var t = v.Text(title, 22, Ink, Bold);
            Label(c, t, new(16, 12));
            double y = 56;
            foreach (var (color, text) in legend)
            {
                var b = new SolidColorBrush(color);
                var l = v.Text(text, 15, Ink);
                c.DrawRoundedRectangle(Halo, null, new Rect(12, y - 3, l.Width + 40, 26), 3, 3);
                c.DrawRectangle(b, null, new Rect(16, y, 20, 20));
                c.DrawText(l, new(44, y));
                y += 27;
            }
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v); bmp.Render(top);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(file);
        enc.Save(f);
    }
}
