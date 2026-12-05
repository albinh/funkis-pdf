using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FunkisPdf.Model;
using FunkisPdf.Pdf;
using Job = FunkisPdf.UI.RenderService.Job;
using RKind = FunkisPdf.UI.RenderService.Kind;

namespace FunkisPdf.UI;

public enum Tool { Pan, Length, Area, Calibrate, Pen, Text }

/// <summary>
/// The drawing surface. Pages are stacked vertically in "document coordinates" (points). Each visible page is shown
/// with a low-resolution preview, and on top of it a sharp cut-out at exact screen resolution that is rendered
/// in the background once the view has been still for a moment.
/// </summary>
public sealed class PdfCanvas : Control
{
    readonly RenderService _rs;
    DocumentSession? _s;

    double _zoom = 1;          // screen DIPs per point
    Vector _scroll;            // document coordinate at the view's top left corner
    Rect[] _pages = [];        // per display position, in document coordinates
    Size _docSize;
    bool _needFit = true;
    Size _lastWindowSize;     // to tell a resized window from a panel being shown or hidden
    const double Gap = 16, DocMargin = 28;
    const double PreviewMaxPx = 1400;

    readonly Dictionary<int, Bitmap> _preview = new();
    readonly LinkedList<int> _previewLru = new();
    HashSet<int> _previewRequested = [];
    readonly Dictionary<int, (Bitmap Bmp, Rect Region, double Scale)> _detail = new();
    readonly DispatcherTimer _detailTimer;

    Tool _tool = Tool.Pan;
    Measurement? _draft;
    Point _hover;              // page coordinate (on page _hoverVi), already snapped
    int _hoverVi = -1;
    bool _hoverValid;
    Snap _snap;
    Measurement? _selected;

    readonly Dictionary<int, SnapIndex> _snapIdx = new();
    readonly HashSet<int> _snapLoading = [];
    const double SnapRadiusPx = 12;

    bool _panning, _panMoved;
    Point _panStart;
    Vector _scrollStart;

    public event Action? ViewChanged;
    public event Action? MeasurementsChanged;
    /// <summary>Called when a measurement starts on a page without a scale. Should return true if there is a scale now.</summary>
    public Func<int, Task<bool>>? EnsureScale;
    /// <summary>Called when the calibration line has been drawn: (source page, length in points).</summary>
    public Func<int, double, Task>? CalibrationMeasured;

    public bool SpaceDown { get; set; }

    bool _presentation;
    /// <summary>Full-screen presentation: black background, no scroll indicator.</summary>
    public bool Presentation { get => _presentation; set { _presentation = value; InvalidateVisual(); } }
    public double Zoom => _zoom;
    public Measurement? Selected => _selected;
    public Measurement? Draft => _draft;
    double RenderScale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    public PdfCanvas(RenderService rs)
    {
        _rs = rs;
        _rs.Completed += OnRendered;
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _detailTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _detailTimer.Tick += (_, _) => UpdateDetail();
        UpdateCursor();
    }

    public Tool Tool
    {
        get => _tool;
        set { FinishText(); _ink = null; _tool = value; _draft = null; _hoverValid = false; UpdateCursor(); InvalidateVisual(); }
    }

    // ---------- Document ----------

    public void SetSession(DocumentSession? s, bool keepView)
    {
        _s = s;
        _draft = null;
        _ink = null;
        _editing = null;
        _sketchUndo.Clear();
        _selected = null;
        _hoverValid = false;
        _snapIdx.Clear();
        _snapLoading.Clear();
        ClearBitmaps();
        Relayout();
        if (!keepView) _needFit = true;
        if (_needFit) TryInitialFit(); else Clamp();
        InvalidateVisual();
        ScheduleDetail();
        ViewChanged?.Invoke();
    }

    /// <summary>The page order has changed (the bitmaps are still valid, they are per source page).</summary>
    public void OrderChanged()
    {
        Relayout();
        Clamp();
        InvalidateVisual();
        ScheduleDetail();
        ViewChanged?.Invoke();
    }

    /// <summary>Pages have been rotated: their images and snap data are no longer valid.</summary>
    public void PagesRotated(IEnumerable<int> srcPages)
    {
        FinishText();
        _ink = null;
        _draft = null;
        _hoverValid = false;
        foreach (var p in srcPages)
        {
            if (_preview.Remove(p, out var b)) b.Dispose();
            _previewLru.Remove(p);
            if (_detail.Remove(p, out var d)) d.Bmp.Dispose();
            _snapIdx.Remove(p);
            _snapLoading.Remove(p);
        }
        _previewRequested = [];
        Relayout();
        Clamp();
        InvalidateVisual();
        ScheduleDetail();
        ViewChanged?.Invoke();
    }

    void ClearBitmaps()
    {
        foreach (var b in _preview.Values) b.Dispose();
        _preview.Clear();
        _previewLru.Clear();
        _previewRequested = [];
        foreach (var d in _detail.Values) d.Bmp.Dispose();
        _detail.Clear();
    }

    void Relayout()
    {
        if (_s == null || _s.Order.Count == 0) { _pages = []; _docSize = default; return; }
        var sizes = _s.Doc.PageSizes;
        var order = _s.Order;
        double maxW = order.Max(i => sizes[i].Width);
        _pages = new Rect[order.Count];
        double y = DocMargin;
        for (int i = 0; i < order.Count; i++)
        {
            var sz = sizes[order[i]];
            _pages[i] = new Rect(DocMargin + (maxW - sz.Width) / 2, y, sz.Width, sz.Height);
            y += sz.Height + Gap;
        }
        _docSize = new Size(maxW + 2 * DocMargin, y - Gap + DocMargin);
    }

    // ---------- View ----------

    Rect ViewRect => new(_scroll.X, _scroll.Y, Bounds.Width / _zoom, Bounds.Height / _zoom);

    public int CurrentPage
    {
        get
        {
            if (_pages.Length == 0) return 0;
            var v = ViewRect;
            int best = 0; double bestArea = -1;
            for (int i = 0; i < _pages.Length; i++)
            {
                var r = _pages[i].Intersect(v);
                var a = r.Width * r.Height;
                if (a > bestArea + 1e-9) { bestArea = a; best = i; }
                if (_pages[i].Y > v.Bottom) break;
            }
            return best;
        }
    }

    void Clamp()
    {
        if (Bounds.Width <= 0 || _pages.Length == 0) return;
        var vw = Bounds.Width / _zoom;
        var vh = Bounds.Height / _zoom;
        // You may pan until the document's edge reaches the middle of the view.
        double x = Math.Clamp(_scroll.X, -vw / 2, Math.Max(-vw / 2, _docSize.Width - vw / 2));
        double y = Math.Clamp(_scroll.Y, -vh / 2, Math.Max(-vh / 2, _docSize.Height - vh / 2));
        if (_docSize.Width * _zoom <= Bounds.Width) x = (_docSize.Width - vw) / 2;
        _scroll = new Vector(x, y);
    }

    void ViewUpdated()
    {
        Clamp();
        InvalidateVisual();
        ScheduleDetail();
        ViewChanged?.Invoke();
    }

    void TryInitialFit()
    {
        if (Bounds.Width <= 0 || _pages.Length == 0) return;
        _needFit = false;
        FitPage(0);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // Only when the window itself changed size: showing the page panel or the search bar just makes room.
        var top = TopLevel.GetTopLevel(this)?.ClientSize ?? default;
        bool windowResized = top != _lastWindowSize && _lastWindowSize != default;
        _lastWindowSize = top;
        if (_needFit) { TryInitialFit(); return; }

        // The window was resized or maximised: zoom with it.
        var o = e.PreviousSize;
        var n = e.NewSize;
        if (windowResized && o.Width > 0 && o.Height > 0 && n.Width > 0 && n.Height > 0 && _pages.Length > 0)
        {
            // A whole page fitted to the view stays fitted to it.
            int cur = CurrentPage;
            var r = _pages[cur];
            double pad = _presentation ? 4 : 24;
            var view = new Rect(_scroll.X, _scroll.Y, o.Width / _zoom, o.Height / _zoom);
            double fitZoom = Math.Min((o.Width - 2 * pad) / r.Width, (o.Height - 2 * pad) / r.Height);
            if (view.Contains(r) && _zoom >= fitZoom * 0.9) { FitPage(cur); return; }

            // Otherwise the same centre, zoomed by the change in size (the geometric mean of width and height,
            // so making the window smaller and then larger again gives back the same view).
            var center = new Point(_scroll.X + o.Width / _zoom / 2, _scroll.Y + o.Height / _zoom / 2);
            _zoom = Math.Clamp(_zoom * Math.Sqrt(n.Width / o.Width * (n.Height / o.Height)), 0.01, 64);
            _scroll = new Vector(center.X - n.Width / _zoom / 2, center.Y - n.Height / _zoom / 2);
        }
        ViewUpdated();
    }

    public void FitPage(int? viewIndex = null)
    {
        if (_pages.Length == 0 || Bounds.Width <= 0) return;
        var r = _pages[Math.Clamp(viewIndex ?? CurrentPage, 0, _pages.Length - 1)];
        double pad = _presentation ? 4 : 24;
        _zoom = Math.Clamp(Math.Min((Bounds.Width - 2 * pad) / r.Width, (Bounds.Height - 2 * pad) / r.Height), 0.01, 64);
        _scroll = new Vector(r.Center.X - Bounds.Width / _zoom / 2, r.Center.Y - Bounds.Height / _zoom / 2);
        ViewUpdated();
    }

    public void FitWidth()
    {
        if (_pages.Length == 0 || Bounds.Width <= 0) return;
        var r = _pages[CurrentPage];
        var oldTop = _scroll.Y;
        _zoom = Math.Clamp((Bounds.Width - 48) / r.Width, 0.01, 64);
        _scroll = new Vector(r.Center.X - Bounds.Width / _zoom / 2, Math.Max(oldTop, r.Y - 12 / _zoom));
        ViewUpdated();
    }

    public void ZoomBy(double factor, Point? screen = null)
    {
        var p = screen ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var docX = p.X / _zoom + _scroll.X;
        var docY = p.Y / _zoom + _scroll.Y;
        _zoom = Math.Clamp(_zoom * factor, 0.01, 64);
        _scroll = new Vector(docX - p.X / _zoom, docY - p.Y / _zoom);
        ViewUpdated();
    }

    public void SetZoom(double zoom) => ZoomBy(zoom / _zoom);

    public void ScrollToPage(int viewIndex)
    {
        if (viewIndex < 0 || viewIndex >= _pages.Length) return;
        var r = _pages[viewIndex];
        var vh = Bounds.Height / _zoom;
        // If the page fits: centre it. Otherwise: show its top edge.
        var y = r.Height <= vh ? r.Center.Y - vh / 2 : r.Y - 12 / _zoom;
        _scroll = new Vector(_scroll.X, y);
        ViewUpdated();
    }

    public void ScrollBy(double dxScreen, double dyScreen)
    {
        _scroll = new Vector(_scroll.X + dxScreen / _zoom, _scroll.Y + dyScreen / _zoom);
        ViewUpdated();
    }

    // ---------- Coordinates ----------

    Point PageToScreen(int vi, Point local) =>
        new((_pages[vi].X + local.X - _scroll.X) * _zoom, (_pages[vi].Y + local.Y - _scroll.Y) * _zoom);

    Point ScreenToPage(int vi, Point s) =>
        new(s.X / _zoom + _scroll.X - _pages[vi].X, s.Y / _zoom + _scroll.Y - _pages[vi].Y);

    Rect DocToScreen(Rect r) => new((r.X - _scroll.X) * _zoom, (r.Y - _scroll.Y) * _zoom, r.Width * _zoom, r.Height * _zoom);

    int HitPage(Point s)
    {
        var d = new Point(s.X / _zoom + _scroll.X, s.Y / _zoom + _scroll.Y);
        for (int i = 0; i < _pages.Length; i++) if (_pages[i].Contains(d)) return i;
        return -1;
    }

    int ViewIndexOf(int src) => _s?.Order.IndexOf(src) ?? -1;

    IEnumerable<int> VisiblePages(Rect view)
    {
        for (int i = 0; i < _pages.Length; i++)
        {
            if (_pages[i].Bottom < view.Top) continue;
            if (_pages[i].Top > view.Bottom) yield break;
            if (_pages[i].Intersects(view)) yield return i;
        }
    }

    // ---------- Rendering in the background ----------

    double PreviewScale(int src)
    {
        var sz = _s!.Doc.PageSizes[src];
        return Math.Min(PreviewMaxPx / Math.Max(sz.Width, sz.Height), 3.0);
    }

    void ScheduleDetail()
    {
        _detailTimer.Stop();
        _detailTimer.Start();
    }

    void UpdateDetail()
    {
        _detailTimer.Stop();
        if (_s == null || Bounds.Width <= 0) return;
        double scale = _zoom * RenderScale;
        var view = ViewRect;
        var ext = view.Inflate(new Thickness(view.Width * 0.3, view.Height * 0.3));
        var jobs = new List<Job>();
        var keep = new HashSet<int>();

        foreach (var vi in VisiblePages(view))
        {
            var pr = _pages[vi];
            int src = _s.Order[vi];
            if (scale <= PreviewScale(src) * 1.05) continue; // the preview is enough
            keep.Add(src);

            var origin = new Vector(-pr.X, -pr.Y);
            var need = pr.Intersect(view).Translate(origin);
            if (_detail.TryGetValue(src, out var d) && Math.Abs(d.Scale - scale) < 1e-9 && Contains(d.Region, need, 0.5 / scale))
                continue;

            var region = pr.Intersect(ext).Translate(origin);
            if (region.Width * scale * region.Height * scale > 20e6) region = need;
            // Put the cut-out on whole pixels so the image is razor sharp.
            double x0 = Math.Floor(region.X * scale) / scale, y0 = Math.Floor(region.Y * scale) / scale;
            int w = (int)Math.Ceiling((region.Right - x0) * scale), h = (int)Math.Ceiling((region.Bottom - y0) * scale);
            if (w <= 0 || h <= 0 || (long)w * h > 40_000_000) continue;
            jobs.Add(new Job(RKind.Detail, src, scale, new Rect(x0, y0, w / scale, h / scale), w, h));
        }

        foreach (var src in _detail.Keys.ToList())
            if (!keep.Contains(src)) { _detail[src].Bmp.Dispose(); _detail.Remove(src); }

        _rs.SetJobs(RKind.Detail, jobs);
    }

    static bool Contains(Rect outer, Rect inner, double tol) =>
        inner.X >= outer.X - tol && inner.Y >= outer.Y - tol && inner.Right <= outer.Right + tol && inner.Bottom <= outer.Bottom + tol;

    void RequestPreviews(Rect view)
    {
        if (_s == null) return;
        var want = new List<int>();
        var ext = view.Inflate(new Thickness(0, view.Height));
        foreach (var vi in VisiblePages(ext))
        {
            int src = _s.Order[vi];
            if (!_preview.ContainsKey(src)) want.Add(src);
        }
        if (want.Count == 0 || want.All(_previewRequested.Contains)) return;
        _previewRequested = [.. want];
        var jobs = want.Select(src =>
        {
            var sz = _s.Doc.PageSizes[src];
            var sc = PreviewScale(src);
            int w = Math.Max(1, (int)Math.Round(sz.Width * sc)), h = Math.Max(1, (int)Math.Round(sz.Height * sc));
            return new Job(RKind.Preview, src, sc, new Rect(0, 0, sz.Width, sz.Height), w, h);
        }).ToList();
        Dispatcher.UIThread.Post(() => _rs.SetJobs(RKind.Preview, jobs));
    }

    void OnRendered(Job job, Bitmap bmp)
    {
        if (_s == null) return;
        if (job.Kind == RKind.Preview)
        {
            if (_preview.Remove(job.Page, out var old)) old.Dispose();
            _preview[job.Page] = bmp;
            _previewLru.Remove(job.Page);
            _previewLru.AddFirst(job.Page);
            _previewRequested.Remove(job.Page);
            while (_previewLru.Count > 30)
            {
                var last = _previewLru.Last!.Value;
                _previewLru.RemoveLast();
                if (_preview.Remove(last, out var b)) b.Dispose();
            }
            InvalidateVisual();
        }
        else if (job.Kind == RKind.Detail)
        {
            // Even an image for an older zoom level is better than none; it is placed by its own cut-out.
            if (_detail.Remove(job.Page, out var old)) old.Bmp.Dispose();
            _detail[job.Page] = (bmp, job.Region, job.Scale);
            InvalidateVisual();
        }
    }

    // ---------- Drawing ----------

    static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);

    // While taking a snapshot: only the pages, measurements and sketches – no cursor marker, hints, selection or search hits.
    bool _clean;

    /// <summary>
    /// Image of what is visible of the page in view (the one taking up most of the screen), with measurements
    /// and sketches, at the screen's resolution (<paramref name="scaling"/> pixels per DIP). Null if no page is visible.
    /// </summary>
    public Bitmap? Snapshot(double scaling)
    {
        if (_s == null || _pages.Length == 0) return null;
        FinishText();
        var screen = new Rect(Bounds.Size);
        var area = VisiblePages(ViewRect)
            .Select(vi => DocToScreen(_pages[vi]).Intersect(screen))
            .Where(r => r.Width >= 1 && r.Height >= 1)
            .OrderByDescending(r => r.Width * r.Height)
            .FirstOrDefault();
        if (area == default) return null;
        // Whole pixels, so the page image stays sharp.
        area = new Rect(Math.Floor(area.X), Math.Floor(area.Y), Math.Ceiling(area.Width), Math.Ceiling(area.Height));
        var rtb = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(area.Width * scaling), (int)Math.Ceiling(area.Height * scaling)),
            new Vector(96 * scaling, 96 * scaling));
        _clean = true;
        try
        {
            using var dc = rtb.CreateDrawingContext();
            using (dc.PushTransform(Matrix.CreateTranslation(-area.X, -area.Y)))
                Render(dc);
        }
        finally { _clean = false; }
        return rtb;
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(_presentation ? Brushes.Black : Pal.Canvas, new Rect(Bounds.Size));
        if (_s == null || _pages.Length == 0) return;

        var view = ViewRect;
        var shadow = Pal.PageShadow;
        foreach (var vi in VisiblePages(view))
        {
            int src = _s.Order[vi];
            var r = DocToScreen(_pages[vi]);
            if (!_presentation) ctx.FillRectangle(shadow, r.Inflate(1).Translate(new Vector(0, 1)));
            ctx.FillRectangle(Brushes.White, r);
            if (_preview.TryGetValue(src, out var pb))
                ctx.DrawImage(pb, new Rect(pb.Size), r);
            if (_detail.TryGetValue(src, out var d))
            {
                var dr = d.Region.Translate(new Vector(_pages[vi].X, _pages[vi].Y));
                using (ctx.PushClip(r))
                    ctx.DrawImage(d.Bmp, new Rect(d.Bmp.Size), DocToScreen(dr));
            }
        }
        RequestPreviews(view);

        // Search hits
        if (_hits.Count > 0 && !_clean)
        {
            for (int h = 0; h < _hits.Count; h++)
            {
                var hit = _hits[h];
                int vi = ViewIndexOf(hit.Page);
                if (vi < 0 || !_pages[vi].Intersects(view)) continue;
                bool cur = h == _hitIndex;
                foreach (var r in hit.Rects)
                {
                    var sr = new Rect(PageToScreen(vi, r.TopLeft), PageToScreen(vi, r.BottomRight)).Normalize();
                    if (cur) sr = sr.Inflate(1.5);
                    ctx.DrawRectangle(cur ? HitCurrentBrush : HitBrush, cur ? HitCurrentPen : null, sr, 2, 2);
                }
            }
        }

        // Measurements
        foreach (var m in _s.Measurements)
        {
            int vi = ViewIndexOf(m.Page);
            if (vi < 0 || !_pages[vi].Intersects(view)) continue;
            DrawMeasurement(ctx, m, vi, m.Points, m == _selected && !_clean, false);
        }
        if (_draft != null && !_clean)
        {
            int vi = ViewIndexOf(_draft.Page);
            if (vi >= 0)
            {
                var pts = new List<Point>(_draft.Points);
                if (_hoverValid) pts.Add(_hover);
                DrawMeasurement(ctx, _draft, vi, pts, true, true);
            }
        }

        if (_ink != null && ViewIndexOf(_ink.Page) is int ivi and >= 0)
            DrawMeasurement(ctx, _ink, ivi, _ink.Points, false, true);

        if (_clean) return;
        if (_tool is not (Tool.Pan or Tool.Pen or Tool.Text) && _hoverValid && _snap.Kind != SnapKind.None && _hoverVi >= 0 && _hoverVi < _pages.Length)
            DrawSnapMarker(ctx, PageToScreen(_hoverVi, _snap.Point), _snap);
        if (_draft != null && _hoverValid && _hoverVi >= 0 && _snap.Kind is not (SnapKind.Finish or SnapKind.Close))
            DrawDraftHint(ctx, _lastPointer);

        if (!_presentation) DrawScrollIndicator(ctx);
    }

    static readonly IBrush SnapBrush = new SolidColorBrush(Color.Parse("#0E8F63"));
    static readonly IPen SnapPen = new Pen(SnapBrush, 1.6);
    static readonly IPen SnapHalo = new Pen(Brushes.White, 4);

    static void DrawSnapMarker(DrawingContext ctx, Point p, Snap s)
    {
        const double r = 6;
        void Both(Action<IPen> draw) { draw(SnapHalo); draw(SnapPen); }
        switch (s.Kind)
        {
            case SnapKind.Endpoint:
                Both(pen => ctx.DrawRectangle(null, pen, new Rect(p.X - r, p.Y - r, 2 * r, 2 * r)));
                break;
            case SnapKind.Intersection:
                Both(pen => { ctx.DrawLine(pen, new Point(p.X - r, p.Y - r), new Point(p.X + r, p.Y + r)); ctx.DrawLine(pen, new Point(p.X - r, p.Y + r), new Point(p.X + r, p.Y - r)); });
                break;
            case SnapKind.Midpoint:
                var tri = new StreamGeometry();
                using (var g = tri.Open()) { g.BeginFigure(new Point(p.X, p.Y - r), false); g.LineTo(new Point(p.X + r, p.Y + r * 0.8)); g.LineTo(new Point(p.X - r, p.Y + r * 0.8)); g.EndFigure(true); }
                Both(pen => ctx.DrawGeometry(null, pen, tri));
                break;
            case SnapKind.Perpendicular:
                Both(pen => { ctx.DrawLine(pen, new Point(p.X - r, p.Y + r), new Point(p.X + r, p.Y + r)); ctx.DrawLine(pen, new Point(p.X - r, p.Y + r), new Point(p.X - r, p.Y - r)); ctx.DrawLine(pen, new Point(p.X - r, p.Y), new Point(p.X, p.Y)); ctx.DrawLine(pen, new Point(p.X, p.Y), new Point(p.X, p.Y + r)); });
                break;
            case SnapKind.OnLine:
                Both(pen => ctx.DrawEllipse(null, pen, p, r * 0.8, r * 0.8));
                break;
            case SnapKind.Finish:
            case SnapKind.Close:
                ctx.DrawEllipse(new SolidColorBrush(Colors.White, 0.9), SnapHalo, p, r * 1.4, r * 1.4);
                ctx.DrawEllipse(null, new Pen(SnapBrush, 2), p, r * 1.4, r * 1.4);
                break;
        }
        ctx.DrawEllipse(SnapBrush, null, p, 1.6, 1.6);
        var ft = new FormattedText(s.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, 11, SnapBrush);
        var box = new Rect(p.X + 12, p.Y + 10, ft.Width + 8, ft.Height + 2);
        ctx.DrawRectangle(new SolidColorBrush(Colors.White, 0.92), new Pen(SnapBrush, 0.8), box, 3, 3);
        ctx.DrawText(ft, new Point(box.X + 4, box.Y + 1));
    }

    void DrawDraftHint(DrawingContext ctx, Point at)
    {
        var n = _draft!.Points.Count;
        string? hint = _draft.Kind switch
        {
            MeasureKind.Length when n >= 2 => L.T("Double-click or click the last point to finish"),
            MeasureKind.Length => L.T("Click for the next point"),
            MeasureKind.Area when n >= 3 => L.T("Click the start point or double-click to close"),
            MeasureKind.Area => L.T("Click around the area"),
            MeasureKind.Calibrate => L.T("Click at the end of the dimension"),
            _ => null,
        };
        if (hint == null) return;
        var ft = new FormattedText(hint, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 11,
            new SolidColorBrush(Color.Parse("#5F5E5A")));
        var box = new Rect(at.X + 14, at.Y - 30 - ft.Height, ft.Width + 10, ft.Height + 4); // above the cursor, clear of the total and snap labels
        ctx.DrawRectangle(new SolidColorBrush(Colors.White, 0.88), new Pen(new SolidColorBrush(Colors.Black, 0.12), 0.8), box, 3, 3);
        ctx.DrawText(ft, new Point(box.X + 5, box.Y + 2));
    }

    // ---------- Snapping ----------

    void EnsureSnapIndex(int src)
    {
        if (_s == null || _snapIdx.ContainsKey(src) || !_snapLoading.Add(src)) return;
        var session = _s;
        var doc = _s.Doc;
        Task.Run(() => new SnapIndex(doc.GetLineSegments(src))).ContinueWith(t =>
        {
            if (!ReferenceEquals(_s, session)) return;
            _snapLoading.Remove(src);
            if (t.IsCompletedSuccessfully) _snapIdx[src] = t.Result;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Mouse point -> page point with snapping (and a straight line if Shift).</summary>
    Point SnapPoint(int vi, Point screen, KeyModifiers mods, out Snap snap)
    {
        var local = ScreenToPage(vi, screen);
        int src = _s!.Order[vi];
        EnsureSnapIndex(src);
        _snapIdx.TryGetValue(src, out var idx);
        bool noSnap = mods.HasFlag(KeyModifiers.Alt);
        Point? from = _draft != null && _draft.Points.Count > 0 ? _draft.Points[^1] : null;
        var r = SnapRadiusPx / _zoom;
        snap = new Snap(SnapKind.None, local);

        if (mods.HasFlag(KeyModifiers.Shift) && from is Point f)
        {
            bool horizontal = Math.Abs(local.X - f.X) >= Math.Abs(local.Y - f.Y);
            var o = Ortho(f, local);
            if (!noSnap && idx != null)
            {
                var s = idx.FindOnRay(o, f, horizontal, r);
                if (s.Kind != SnapKind.None) { snap = s; return s.Point; }
            }
            return o;
        }
        if (noSnap || idx == null) return local;
        snap = idx.Find(local, r, from);
        return snap.Point;
    }

    void DrawMeasurement(DrawingContext ctx, Measurement m, int vi, IReadOnlyList<Point> pts, bool selected, bool draft)
    {
        if (pts.Count == 0) return;
        var sp = pts.Select(p => PageToScreen(vi, p)).ToList();
        double? k = _s!.Scales.TryGetValue(m.Page, out var kk) ? kk : null;

        switch (m.Kind)
        {
            case MeasureKind.Length:
            case MeasureKind.Calibrate:
            {
                var color = m.Kind == MeasureKind.Length ? Pal.LengthColor : Pal.CalibColor;
                var brush = new SolidColorBrush(color);
                var pen = new Pen(brush, selected ? 2.2 : 1.7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                if (sp.Count >= 2)
                {
                    // One continuous line gives clean corners in chained dimensions.
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(sp[0], false);
                        for (int i = 1; i < sp.Count; i++) g.LineTo(sp[i]);
                        g.EndFigure(false);
                    }
                    ctx.DrawGeometry(null, pen, geo);
                    // Ticks only at the start and end; break points get a discreet dot.
                    DrawTick(ctx, pen, sp[0], sp[1]);
                    DrawTick(ctx, pen, sp[^1], sp[^2]);
                    for (int i = 1; i < sp.Count - 1; i++) ctx.DrawEllipse(brush, null, sp[i], 2.6, 2.6);
                }
                else ctx.DrawEllipse(brush, null, sp[0], 2.5, 2.5);

                if (k is double kv && sp.Count >= 2 && m.Kind == MeasureKind.Length)
                {
                    var labelColor = Pal.LengthLabel;
                    if (sp.Count == 2)
                        DrawSegLabel(ctx, sp[0], sp[1], Fmt.Mm(Measurement.Dist(pts[0], pts[1]) * kv), labelColor, 12);
                    else
                    {
                        for (int i = 1; i < sp.Count; i++)
                            if (Measurement.Dist(sp[i - 1], sp[i]) > 60)
                                DrawSegLabel(ctx, sp[i - 1], sp[i], Fmt.Mm(Measurement.Dist(pts[i - 1], pts[i]) * kv), Color.FromArgb(215, labelColor.R, labelColor.G, labelColor.B), 11);
                        DrawEndLabel(ctx, sp[^2], sp[^1], L.T("Total ") + Fmt.Mm(Measurement.PathLength(pts) * kv), labelColor, 12);
                    }
                }
                break;
            }
            case MeasureKind.Area:
            {
                var brush = new SolidColorBrush(Pal.AreaColor);
                if (sp.Count >= 2)
                {
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(sp[0], true);
                        for (int i = 1; i < sp.Count; i++) g.LineTo(sp[i]);
                        g.EndFigure(true);
                    }
                    var pen = new Pen(brush, selected ? 2 : 1.4) { DashStyle = new DashStyle([4, 3], 0) };
                    ctx.DrawGeometry(new SolidColorBrush(Pal.AreaColor, 0.14), pen, geo);
                }
                else ctx.DrawEllipse(brush, null, sp[0], 2.5, 2.5);

                if (k is double kv && pts.Count >= 3)
                {
                    var c = PageToScreen(vi, Measurement.Centroid(pts));
                    DrawLabel(ctx, c, Fmt.M2(Measurement.PolygonArea(pts) * kv * kv), Pal.AreaLabel, 12);
                }
                break;
            }
            case MeasureKind.Ink:
            {
                var w = Math.Max(1, m.Size * _zoom);
                if (selected) DrawInk(ctx, sp, new Pen(new SolidColorBrush(Pal.SketchColor, 0.25), w + 6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
                DrawInk(ctx, sp, new Pen(new SolidColorBrush(Pal.SketchColor), w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));
                break;
            }
            case MeasureKind.Text:
            {
                var r = TextRect(m, vi);
                bool editing = m == _editing;
                if (selected || editing)
                    ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Pal.SketchColor, 0.6), 1) { DashStyle = new DashStyle([3, 2], 0) }, r.Inflate(3), 2, 2);
                if (m.Text.Length > 0) ctx.DrawText(TextFt(m.Text, m.Size), r.TopLeft);
                else if (editing) ctx.DrawText(TextFt(L.T("Type text…"), m.Size, 0.45), r.TopLeft);
                if (editing)
                {
                    // Caret after the last character.
                    var lines = m.Text.Split('\n');
                    var last = TextFt(lines[^1], m.Size);
                    var lh = TextFt("Ag", m.Size).Height;
                    var x = r.X + (lines[^1].Length > 0 ? last.WidthIncludingTrailingWhitespace : 0) + 1;
                    var y = r.Y + lh * (lines.Length - 1);
                    ctx.DrawLine(new Pen(new SolidColorBrush(Pal.SketchColor), 1.5), new Point(x, y + 2), new Point(x, y + lh - 2));
                }
                break;
            }
        }
        if (m.IsSketch) return;

        if (selected && !draft)
        {
            var handleColor = m.Kind == MeasureKind.Area ? Pal.AreaLabel : Pal.LengthLabel;
            var hp = new Pen(new SolidColorBrush(handleColor), 1.2);
            foreach (var p in sp) ctx.DrawRectangle(Brushes.White, hp, new Rect(p.X - 3, p.Y - 3, 6, 6));
        }
    }

    static void DrawTick(DrawingContext ctx, IPen pen, Point at, Point toward)
    {
        var dx = toward.X - at.X; var dy = toward.Y - at.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return;
        var nx = -dy / len * 6; var ny = dx / len * 6;
        ctx.DrawLine(pen, new Point(at.X - nx, at.Y - ny), new Point(at.X + nx, at.Y + ny));
    }

    static FormattedText LabelText(string text, double size) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, size, Brushes.White);

    /// <summary>Label next to a segment: offset perpendicular to the line, far enough not to cover it.</summary>
    static void DrawSegLabel(DrawingContext ctx, Point a, Point b, string text, Color bg, double size)
    {
        var ft = LabelText(text, size);
        double w = ft.Width + 12, h = ft.Height + 4;
        var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) { DrawLabel(ctx, mid, ft, bg); return; }
        // Turn the text along the line, but always readable: the angle is kept within [-90°, 90°),
        // so vertical dimensions read bottom to top and end up left of the line (as on a drawing).
        var angle = Math.Atan2(dy, dx);
        if (angle >= Math.PI / 2 - 1e-9) angle -= Math.PI;
        else if (angle < -Math.PI / 2 - 1e-9) angle += Math.PI;
        // The text's "up" on screen (y down): (sin θ, -cos θ). Put the label just above the line.
        var up = new Vector(Math.Sin(angle), -Math.Cos(angle));
        var center = mid + up * (3 + h / 2);
        var rect = new Rect(-w / 2, -h / 2, w, h);
        using (ctx.PushTransform(Matrix.CreateRotation(angle) * Matrix.CreateTranslation(center.X, center.Y)))
        {
            ctx.DrawRectangle(new SolidColorBrush(bg), null, rect, 4, 4);
            ctx.DrawText(ft, new Point(rect.X + 6, rect.Y + 2));
        }
    }

    /// <summary>Label in the extension of the last segment.</summary>
    static void DrawEndLabel(DrawingContext ctx, Point prev, Point end, string text, Color bg, double size)
    {
        var ft = LabelText(text, size);
        double w = ft.Width + 12, h = ft.Height + 4;
        var dx = end.X - prev.X; var dy = end.Y - prev.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) { DrawLabel(ctx, new Point(end.X, end.Y - h), ft, bg); return; }
        dx /= len; dy /= len;
        var off = 10 + Math.Abs(dx) * w / 2 + Math.Abs(dy) * h / 2;
        DrawLabel(ctx, new Point(end.X + dx * off, end.Y + dy * off), ft, bg);
    }

    static void DrawLabel(DrawingContext ctx, Point center, string text, Color bg, double size) =>
        DrawLabel(ctx, center, LabelText(text, size), bg);

    static void DrawLabel(DrawingContext ctx, Point center, FormattedText ft, Color bg)
    {
        var w = ft.Width + 12; var h = ft.Height + 4;
        var r = new Rect(center.X - w / 2, center.Y - h / 2, w, h);
        ctx.DrawRectangle(new SolidColorBrush(bg), null, r, 4, 4);
        ctx.DrawText(ft, new Point(r.X + 6, r.Y + 2));
    }

    void DrawScrollIndicator(DrawingContext ctx)
    {
        var vh = Bounds.Height / _zoom;
        if (_docSize.Height <= vh) return;
        var total = _docSize.Height + vh; // incl. overscroll
        var h = Math.Max(28, Bounds.Height * vh / total);
        var y = (Bounds.Height - h) * Math.Clamp((_scroll.Y + vh / 2) / _docSize.Height, 0, 1);
        ctx.DrawRectangle(Pal.Dark ? new SolidColorBrush(Colors.White, 0.25) : new SolidColorBrush(Colors.Black, 0.22), null,
            new Rect(Bounds.Width - 7, y + 2, 4, h - 4), 2, 2);
    }

    // ---------- Mouse ----------

    void UpdateCursor()
    {
        Cursor = new Cursor(_panning ? StandardCursorType.SizeAll
            : _tool == Tool.Pan ? StandardCursorType.Hand
            : _tool == Tool.Text ? StandardCursorType.Ibeam
            : StandardCursorType.Cross);
    }

    // Full screen: the wheel turns whole pages (as in Acrobat). Small touchpad steps are added up, and after a
    // page turn the wheel rests briefly, so one swipe (which keeps scrolling for a while) turns one page.
    double _wheelSum;
    DateTime _lastWheelTurn;

    void WheelTurnPage(double deltaY)
    {
        if (_s == null) return;
        var now = DateTime.UtcNow;
        if ((now - _lastWheelTurn).TotalMilliseconds < 350) { _wheelSum = 0; return; }
        if (Math.Sign(deltaY) != Math.Sign(_wheelSum)) _wheelSum = 0;
        _wheelSum += deltaY;
        if (Math.Abs(_wheelSum) < 1) return;
        int target = Math.Clamp(CurrentPage + (_wheelSum < 0 ? 1 : -1), 0, _s.PageCount - 1);
        _wheelSum = 0;
        _lastWheelTurn = now;
        if (target != CurrentPage) FitPage(target);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            ZoomBy(Math.Pow(1.2, e.Delta.Y), e.GetPosition(this));
        else if (_presentation)
            WheelTurnPage(e.Delta.Y);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            ScrollBy(-e.Delta.Y * 80, 0);
        else
            ScrollBy(-e.Delta.X * 80, -e.Delta.Y * 80);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var pt = e.GetCurrentPoint(this);
        var pos = pt.Position;
        var props = pt.Properties;

        if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && (_tool == Tool.Pan || SpaceDown)))
        {
            _panning = true; _panMoved = false;
            _panStart = pos; _scrollStart = _scroll;
            e.Pointer.Capture(this);
            UpdateCursor();
            e.Handled = true;
            return;
        }
        if (props.IsRightButtonPressed)
        {
            if (_draft != null) FinishDraft();
            else if (_editing != null) FinishText();
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed || _s == null) return;
        if (_tool == Tool.Pen) { StartInk(pos, e.Pointer); e.Handled = true; return; }
        if (_tool == Tool.Text) { TextClick(pos); e.Handled = true; return; }
        Crash.Fire(MeasureClick(pos, e.ClickCount, e.KeyModifiers));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_panning)
        {
            var dx = pos.X - _panStart.X; var dy = pos.Y - _panStart.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 3) _panMoved = true;
            _scroll = new Vector(_scrollStart.X - dx / _zoom, _scrollStart.Y - dy / _zoom);
            ViewUpdated();
            return;
        }
        if (_ink != null)
        {
            int vi = ViewIndexOf(_ink.Page);
            if (vi >= 0)
            {
                var p = ScreenToPage(vi, pos);
                if (Measurement.Dist(p, _ink.Points[^1]) * _zoom >= 1.5) { _ink.Points.Add(p); InvalidateVisual(); }
            }
            return;
        }
        UpdateHover(pos, e.KeyModifiers);
    }

    Point _lastPointer;

    void UpdateHover(Point pos, KeyModifiers mods)
    {
        _lastPointer = pos;
        if (_s == null || _tool is Tool.Pan or Tool.Pen or Tool.Text) return;
        int vi = _draft != null ? ViewIndexOf(_draft.Page) : HitPage(pos);
        bool was = _hoverValid;
        if (vi < 0) { _hoverValid = false; if (was) InvalidateVisual(); return; }
        _hover = SnapPoint(vi, pos, mods, out _snap);
        _hoverVi = vi;
        if (FinishTarget(vi, pos) is (SnapKind kind, Point target)) { _hover = target; _snap = new Snap(kind, target); }
        _hoverValid = true;
        InvalidateVisual();
        if (_draft != null) MeasurementsChanged?.Invoke();
    }

    const double FinishRadiusPx = 9;

    /// <summary>Is the cursor on the last point (finish length) or the start point (close area)?</summary>
    (SnapKind, Point)? FinishTarget(int vi, Point screen)
    {
        if (_draft == null) return null;
        var pts = _draft.Points;
        if (_draft.Kind == MeasureKind.Area && pts.Count >= 3 && Measurement.Dist(screen, PageToScreen(vi, pts[0])) < FinishRadiusPx)
            return (SnapKind.Close, pts[0]);
        if (_draft.Kind == MeasureKind.Length && pts.Count >= 2 && Measurement.Dist(screen, PageToScreen(vi, pts[^1])) < FinishRadiusPx)
            return (SnapKind.Finish, pts[^1]);
        return null;
    }

    /// <summary>Called when Shift/Alt is pressed or released, so snapping updates without mouse movement.</summary>
    public void ModifiersChanged(KeyModifiers mods) => UpdateHover(_lastPointer, mods);

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverValid && _draft == null) { _hoverValid = false; InvalidateVisual(); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_ink != null) { EndInk(); e.Pointer.Capture(null); return; }
        if (!_panning) return;
        _panning = false;
        e.Pointer.Capture(null);
        UpdateCursor();
        if (!_panMoved && _tool == Tool.Pan) SelectAt(e.GetPosition(this));
    }

    static Point Ortho(Point from, Point p) =>
        Math.Abs(p.X - from.X) >= Math.Abs(p.Y - from.Y) ? new Point(p.X, from.Y) : new Point(from.X, p.Y);

    async Task MeasureClick(Point pos, int clicks, KeyModifiers mods)
    {
        if (_s == null) return;
        var kind = _tool switch
        {
            Tool.Length => MeasureKind.Length,
            Tool.Area => MeasureKind.Area,
            Tool.Calibrate => MeasureKind.Calibrate,
            _ => (MeasureKind?)null,
        };
        if (kind == null) return;

        if (_draft == null)
        {
            if (clicks > 1) return;
            int vi = HitPage(pos);
            if (vi < 0) return;
            int src = _s.Order[vi];
            if (kind != MeasureKind.Calibrate && !_s.Scales.ContainsKey(src))
            {
                if (EnsureScale == null || !await EnsureScale(src) || !_s.Scales.ContainsKey(src)) return;
                // The dialog may have switched tool ("calibrate instead").
                if (_tool switch { Tool.Length => MeasureKind.Length, Tool.Area => MeasureKind.Area, _ => (MeasureKind?)null } != kind) return;
                vi = ViewIndexOf(src);
                if (vi < 0) return;
            }
            var first = SnapPoint(vi, pos, mods, out _);
            _draft = new Measurement(kind.Value, src);
            _draft.Points.Add(first);
            _hover = first;
            _hoverVi = vi;
            _selected = null;
            InvalidateVisual();
            MeasurementsChanged?.Invoke();
            return;
        }

        if (clicks >= 2) { FinishDraft(); return; }

        int dvi = ViewIndexOf(_draft.Page);
        if (dvi < 0) { _draft = null; return; }
        if (FinishTarget(dvi, pos) != null) { FinishDraft(); return; }
        var p = SnapPoint(dvi, pos, mods, out _);
        if (Measurement.Dist(p, _draft.Points[^1]) * _zoom < 2) return;
        _draft.Points.Add(p);

        if (_draft.Kind == MeasureKind.Calibrate && _draft.Points.Count == 2)
        {
            var d = _draft;
            _draft = null;
            InvalidateVisual();
            if (CalibrationMeasured != null)
                await CalibrationMeasured(d.Page, Measurement.Dist(d.Points[0], d.Points[1]));
            return;
        }
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    public void FinishDraft()
    {
        if (_draft == null || _s == null) return;
        var d = _draft;
        _draft = null;
        _hoverValid = false;
        bool ok = d.Kind switch
        {
            MeasureKind.Length => d.Points.Count >= 2,
            MeasureKind.Area => d.Points.Count >= 3,
            _ => false,
        };
        if (ok) { _s.Measurements.Add(d); _selected = d; }
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    /// <summary>Cancels the measurement in progress. Returns false if there was none.</summary>
    public bool CancelDraft()
    {
        if (_draft == null) return false;
        _draft = null;
        _hoverValid = false;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
        return true;
    }

    public bool DeleteSelected()
    {
        if (_selected == null || _s == null) return false;
        _s.Measurements.Remove(_selected);
        _selected = null;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
        return true;
    }

    public void ClearSelection()
    {
        _selected = null;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    void SelectAt(Point s)
    {
        if (_s == null) return;
        Measurement? hit = null;
        double best = 7;
        foreach (var m in _s.Measurements)
        {
            int vi = ViewIndexOf(m.Page);
            if (vi < 0) continue;
            if (m.Kind == MeasureKind.Text)
            {
                if (TextRect(m, vi).Inflate(3).Contains(s)) { hit = m; best = 0; }
                continue;
            }
            var sp = m.Points.Select(p => PageToScreen(vi, p)).ToList();
            if (m.Kind == MeasureKind.Ink && sp.Count == 1 && Measurement.Dist(s, sp[0]) < best) { best = Measurement.Dist(s, sp[0]); hit = m; }
            int n = m.Kind == MeasureKind.Area ? sp.Count : sp.Count - 1;
            for (int i = 0; i < n; i++)
            {
                var d = SegDist(s, sp[i], sp[(i + 1) % sp.Count]);
                if (d < best) { best = d; hit = m; }
            }
            if (m.Kind == MeasureKind.Area && hit == null && InsidePolygon(s, sp)) hit = m;
        }
        _selected = hit;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    static double SegDist(Point p, Point a, Point b)
    {
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var l2 = dx * dx + dy * dy;
        var t = l2 < 1e-9 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
        return Measurement.Dist(p, new Point(a.X + t * dx, a.Y + t * dy));
    }

    static bool InsidePolygon(Point p, List<Point> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Status bar text for the selected or ongoing measurement.</summary>
    public string? MeasurementInfo()
    {
        if (_s == null) return null;
        var m = _draft ?? _selected;
        if (m == null) return null;
        var pts = new List<Point>(m.Points);
        if (m == _draft && _hoverValid) pts.Add(_hover);
        if (!_s.Scales.TryGetValue(m.Page, out var k)) return null;
        return m.Kind switch
        {
            MeasureKind.Length when pts.Count >= 2 =>
                pts.Count > 2 ? L.F("Length {0} ({1} segments)", Fmt.Mm(Measurement.PathLength(pts) * k), pts.Count - 1) : L.F("Length {0}", Fmt.Mm(Measurement.PathLength(pts) * k)),
            MeasureKind.Area when pts.Count >= 3 =>
                L.F("Area {0} · Perimeter {1}", Fmt.M2(Measurement.PolygonArea(pts) * k * k), Fmt.M(Measurement.PathLength(pts, true) * k)),
            _ => null,
        };
    }

    // ---------- Search hits ----------

    static readonly IBrush HitBrush = new SolidColorBrush(Color.Parse("#FFD000"), 0.38);
    static readonly IBrush HitCurrentBrush = new SolidColorBrush(Color.Parse("#FF8A00"), 0.42);
    static readonly IPen HitCurrentPen = new Pen(new SolidColorBrush(Color.Parse("#E06A00")), 1.5);
    IReadOnlyList<SearchHit> _hits = [];
    int _hitIndex = -1;

    public void SetSearchHits(IReadOnlyList<SearchHit> hits, int current)
    {
        _hits = hits;
        _hitIndex = current;
        InvalidateVisual();
    }

    /// <summary>Show the hit: zoom in if the text is too small to read, and centre it if it is not visible.</summary>
    public void RevealHit(SearchHit hit)
    {
        int vi = ViewIndexOf(hit.Page);
        if (vi < 0 || Bounds.Width <= 0) return;
        var b = hit.Bounds;
        double lineH = hit.Rects.Min(r => Math.Min(r.Height, r.Width));
        bool readable = lineH * _zoom >= 11;
        var sr = new Rect(PageToScreen(vi, b.TopLeft), PageToScreen(vi, b.BottomRight)).Normalize();
        bool visible = new Rect(Bounds.Size).Deflate(40).Contains(sr);
        if (readable && visible) { InvalidateVisual(); return; }
        if (!readable) _zoom = Math.Clamp(18 / Math.Max(lineH, 0.1), _zoom, 64);
        var c = new Point(_pages[vi].X + b.Center.X, _pages[vi].Y + b.Center.Y);
        _scroll = new Vector(c.X - Bounds.Width / _zoom / 2, c.Y - Bounds.Height / _zoom / 2);
        ViewUpdated();
    }

    // ---------- Sketch: pen and text (shown here only, never saved to the file) ----------

    Measurement? _ink;      // pen stroke in progress
    Measurement? _editing;  // text being typed
    readonly List<Measurement> _sketchUndo = [];

    public bool IsEditingText => _editing != null;
    public bool HasSketchesOnPage => _s != null && _s.Order.Count > 0 && _s.Measurements.Any(m => m.IsSketch && m.Page == _s.Order[CurrentPage]);

    void DrawInk(DrawingContext ctx, List<Point> sp, IPen pen)
    {
        if (sp.Count == 1) { ctx.DrawEllipse(pen.Brush, null, sp[0], pen.Thickness / 2, pen.Thickness / 2); return; }
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(sp[0], false);
            for (int i = 1; i < sp.Count; i++) g.LineTo(sp[i]);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);
    }

    FormattedText TextFt(string text, double size, double opacity = 1) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), Math.Max(1, size * _zoom),
            new SolidColorBrush(Pal.SketchColor, opacity));

    Rect TextRect(Measurement m, int vi)
    {
        var ft = TextFt(m.Text.Length > 0 ? m.Text : L.T("Type text…"), m.Size);
        var p = PageToScreen(vi, m.Points[0]);
        return new Rect(p.X, p.Y, Math.Max(ft.WidthIncludingTrailingWhitespace, 8), ft.Height);
    }

    void StartInk(Point pos, IPointer pointer)
    {
        FinishText();
        int vi = HitPage(pos);
        if (vi < 0 || _s == null) return;
        _ink = new Measurement(MeasureKind.Ink, _s.Order[vi]) { Size = 2.4 / _zoom };
        _ink.Points.Add(ScreenToPage(vi, pos));
        _selected = null;
        pointer.Capture(this);
        InvalidateVisual();
    }

    void EndInk()
    {
        if (_ink == null || _s == null) return;
        _s.Measurements.Add(_ink);
        _sketchUndo.Add(_ink);
        _ink = null;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    void TextClick(Point pos)
    {
        if (_s == null) return;
        // Click on an existing text: continue typing in it.
        foreach (var m in _s.Measurements)
        {
            if (m.Kind != MeasureKind.Text || m == _editing) continue;
            int mvi = ViewIndexOf(m.Page);
            if (mvi >= 0 && TextRect(m, mvi).Inflate(3).Contains(pos))
            {
                FinishText();
                _editing = m;
                _selected = null;
                InvalidateVisual();
                MeasurementsChanged?.Invoke();
                return;
            }
        }
        bool wasEditing = _editing != null;
        FinishText();
        if (wasEditing) return; // the first click outside only finishes
        int vi = HitPage(pos);
        if (vi < 0) return;
        var size = 15 / _zoom;
        var t = new Measurement(MeasureKind.Text, _s.Order[vi]) { Size = size };
        // The click point ends up in the middle of the first line.
        t.Points.Add(ScreenToPage(vi, new Point(pos.X, pos.Y - TextFt("Ag", size).Height / 2)));
        _s.Measurements.Add(t);
        _editing = t;
        _selected = null;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    /// <summary>Finishes text editing. Empty text is removed.</summary>
    public void FinishText()
    {
        if (_editing == null) return;
        var t = _editing;
        _editing = null;
        if (_s != null)
        {
            t.Text = t.Text.TrimEnd();
            if (t.Text.Length == 0) _s.Measurements.Remove(t);
            else if (!_sketchUndo.Contains(t)) _sketchUndo.Add(t);
        }
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_editing == null || string.IsNullOrEmpty(e.Text)) return;
        _editing.Text += e.Text.Replace("\r", "");
        e.Handled = true;
        InvalidateVisual();
    }

    /// <summary>Keys during text editing. Returns true if the key was used.</summary>
    public bool EditKey(Key key, KeyModifiers mods)
    {
        if (_editing == null) return false;
        switch (key)
        {
            case Key.Back:
                if (_editing.Text.Length > 0) _editing.Text = _editing.Text[..^1];
                break;
            case Key.Enter when mods.HasFlag(KeyModifiers.Shift):
                _editing.Text += "\n";
                break;
            case Key.Enter or Key.Escape:
                FinishText();
                break;
            default:
                return false;
        }
        InvalidateVisual();
        return true;
    }

    /// <summary>Undoes the last pen stroke or text. Returns false if there was none.</summary>
    public bool UndoSketch()
    {
        if (_s == null) return false;
        FinishText();
        while (_sketchUndo.Count > 0)
        {
            var m = _sketchUndo[^1];
            _sketchUndo.RemoveAt(_sketchUndo.Count - 1);
            if (_s.Measurements.Remove(m))
            {
                if (_selected == m) _selected = null;
                InvalidateVisual();
                MeasurementsChanged?.Invoke();
                return true;
            }
        }
        return false;
    }

    /// <summary>Removes all sketches (pen and text) on the page shown.</summary>
    public int ClearSketchesOnPage()
    {
        if (_s == null || _s.Order.Count == 0) return 0;
        FinishText();
        int src = _s.Order[CurrentPage];
        int n = _s.Measurements.RemoveAll(m => m.IsSketch && m.Page == src);
        if (_selected is { IsSketch: true }) _selected = null;
        InvalidateVisual();
        MeasurementsChanged?.Invoke();
        return n;
    }
}
