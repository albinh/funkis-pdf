using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FunkisPdf.Model;
using Job = FunkisPdf.UI.RenderService.Job;
using RKind = FunkisPdf.UI.RenderService.Kind;

namespace FunkisPdf.UI;

/// <summary>
/// Page thumbnails. Click selects and shows the page, Ctrl/Shift-click selects several,
/// drag to move. Lives in a ScrollViewer.
/// </summary>
public sealed class ThumbnailList : Control
{
    readonly RenderService _rs;
    DocumentSession? _s;
    readonly Dictionary<int, Bitmap> _thumbs = new();
    HashSet<int> _requested = [];

    const double ThumbW = 104, Top = 14, LabelH = 20, ItemGap = 8;
    double[] _tops = [];
    double[] _heights = [];

    readonly SortedSet<int> _sel = [];
    int _anchor = -1;
    int _current;

    int _pressIndex = -1;
    Point _pressPos;
    bool _dragging;
    int _insertAt = -1;
    KeyModifiers _pressMods;

    public event Action<int>? PageActivated;
    public event Action<List<int>, List<int>>? MoveRequested; // (new order, newly selected positions)
    public event Action? SelectionChanged;

    public ThumbnailList(RenderService rs)
    {
        _rs = rs;
        _rs.Completed += OnRendered;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        Focusable = true;
    }

    public IReadOnlyCollection<int> Selected => _sel;

    public void SetSession(DocumentSession? s)
    {
        _s = s;
        foreach (var b in _thumbs.Values) b.Dispose();
        _thumbs.Clear();
        _requested = [];
        _sel.Clear();
        _anchor = -1;
        _current = 0;
        Relayout();
    }

    public void PagesRotated(IEnumerable<int> srcPages)
    {
        foreach (var p in srcPages) if (_thumbs.Remove(p, out var b)) b.Dispose();
        _requested = [];
        Relayout();
    }

    public void OrderChanged(IEnumerable<int>? selectPositions = null)
    {
        _sel.Clear();
        if (selectPositions != null) foreach (var p in selectPositions) _sel.Add(p);
        Relayout();
        SelectionChanged?.Invoke();
    }

    public int Current
    {
        get => _current;
        set
        {
            if (_current == value) return;
            _current = value;
            InvalidateVisual();
            EnsureVisible(value);
        }
    }

    void Relayout()
    {
        if (_s == null) { _tops = []; _heights = []; InvalidateMeasure(); InvalidateVisual(); return; }
        int n = _s.Order.Count;
        _tops = new double[n];
        _heights = new double[n];
        double y = Top;
        for (int i = 0; i < n; i++)
        {
            var sz = _s.Doc.PageSizes[_s.Order[i]];
            var h = Math.Clamp(ThumbW * sz.Height / Math.Max(1, sz.Width), 30, ThumbW * 1.6);
            _tops[i] = y;
            _heights[i] = h;
            y += h + LabelH + ItemGap;
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double h = _tops.Length == 0 ? 0 : _tops[^1] + _heights[^1] + LabelH + Top;
        return new Size(ThumbW + 40, h);
    }

    ScrollViewer? Scroller => Parent as ScrollViewer;

    Rect VisibleRect()
    {
        var sv = Scroller;
        return sv == null ? new Rect(Bounds.Size) : new Rect(sv.Offset.X, sv.Offset.Y, sv.Viewport.Width, sv.Viewport.Height);
    }

    void EnsureVisible(int i)
    {
        var sv = Scroller;
        if (sv == null || i < 0 || i >= _tops.Length) return;
        var top = _tops[i] - 8;
        var bottom = _tops[i] + _heights[i] + LabelH + 8;
        if (top < sv.Offset.Y) sv.Offset = new Vector(sv.Offset.X, top);
        else if (bottom > sv.Offset.Y + sv.Viewport.Height) sv.Offset = new Vector(sv.Offset.X, bottom - sv.Viewport.Height);
    }

    Rect ThumbRect(int i) => new((Bounds.Width - ThumbW) / 2, _tops[i], ThumbW, _heights[i]);

    int IndexAt(Point p)
    {
        for (int i = 0; i < _tops.Length; i++)
            if (p.Y >= _tops[i] - ItemGap / 2 && p.Y < _tops[i] + _heights[i] + LabelH + ItemGap / 2) return i;
        return -1;
    }

    int InsertIndexAt(Point p)
    {
        for (int i = 0; i < _tops.Length; i++)
            if (p.Y < _tops[i] + _heights[i] / 2) return i;
        return _tops.Length;
    }

    void OnRendered(Job job, Bitmap bmp)
    {
        if (job.Kind != RKind.Thumb || _s == null) return;
        if (_thumbs.Remove(job.Page, out var old)) old.Dispose();
        _thumbs[job.Page] = bmp;
        _requested.Remove(job.Page);
        InvalidateVisual();
    }

    void RequestThumbs(Rect vis)
    {
        if (_s == null) return;
        var ext = vis.Inflate(new Thickness(0, vis.Height));
        var want = new List<int>();
        for (int i = 0; i < _tops.Length; i++)
        {
            if (_tops[i] + _heights[i] < ext.Top || _tops[i] > ext.Bottom) continue;
            var src = _s.Order[i];
            if (!_thumbs.ContainsKey(src)) want.Add(src);
        }
        if (want.Count == 0 || want.All(_requested.Contains)) return;
        _requested = [.. want];
        var scaleFactor = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * 1.5;
        var jobs = want.Select(src =>
        {
            var sz = _s.Doc.PageSizes[src];
            var sc = ThumbW * scaleFactor / Math.Max(1, sz.Width);
            int w = Math.Max(1, (int)Math.Round(sz.Width * sc)), h = Math.Max(1, (int)Math.Round(sz.Height * sc));
            return new Job(RKind.Thumb, src, sc, new Rect(0, 0, sz.Width, sz.Height), w, h);
        }).ToList();
        Dispatcher.UIThread.Post(() => _rs.SetJobs(RKind.Thumb, jobs));
    }

    static readonly Typeface Face = new(FontFamily.Default);

    public override void Render(DrawingContext ctx)
    {
        if (_s == null) return;
        var vis = VisibleRect();
        var accent = Pal.Accent;
        for (int i = 0; i < _tops.Length; i++)
        {
            if (_tops[i] + _heights[i] + LabelH < vis.Top || _tops[i] > vis.Bottom) continue;
            var r = ThumbRect(i);
            var src = _s.Order[i];
            bool sel = _sel.Contains(i);

            ctx.FillRectangle(Brushes.White, r);
            if (_thumbs.TryGetValue(src, out var bmp))
                ctx.DrawImage(bmp, new Rect(bmp.Size), r);
            ctx.DrawRectangle(null, new Pen(sel ? accent : Pal.Line, sel ? 2 : 1), sel ? r.Inflate(1) : r);

            var label = (i + 1).ToString(CultureInfo.InvariantCulture);
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11,
                sel ? accent : i == _current ? Pal.Text : Pal.TextMuted);
            ctx.DrawText(ft, new Point(Bounds.Width / 2 - ft.Width / 2, r.Bottom + 4));
            if (i == _current && !sel)
                ctx.DrawRectangle(Pal.TextMuted, null, new Rect(r.X - 8, r.Y + r.Height / 2 - 8, 3, 16), 1.5, 1.5);
        }

        if (_dragging && _insertAt >= 0)
        {
            double y = _insertAt < _tops.Length ? _tops[_insertAt] - ItemGap / 2 - 1 : _tops[^1] + _heights[^1] + LabelH;
            ctx.DrawRectangle(accent, null, new Rect((Bounds.Width - ThumbW) / 2 - 6, y - 1.5, ThumbW + 12, 3), 1.5, 1.5);
        }
        RequestThumbs(vis);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var pt = e.GetCurrentPoint(this);
        int i = IndexAt(pt.Position);
        if (i < 0) return;
        if (pt.Properties.IsRightButtonPressed)
        {
            if (!_sel.Contains(i)) { _sel.Clear(); _sel.Add(i); _anchor = i; InvalidateVisual(); SelectionChanged?.Invoke(); }
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        _pressIndex = i;
        _pressPos = pt.Position;
        _pressMods = e.KeyModifiers;
        _dragging = false;
        e.Pointer.Capture(this);

        // Clicking an unselected page selects it at once (so it can be dragged).
        if (!_sel.Contains(i) && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _sel.Clear(); _sel.Add(i); _anchor = i;
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pressIndex < 0) return;
        var p = e.GetPosition(this);
        if (!_dragging && Math.Abs(p.Y - _pressPos.Y) + Math.Abs(p.X - _pressPos.X) > 6)
        {
            _dragging = true;
            if (!_sel.Contains(_pressIndex)) { _sel.Clear(); _sel.Add(_pressIndex); }
        }
        if (_dragging)
        {
            _insertAt = InsertIndexAt(p);
            // Auto-scroll near the edges.
            var sv = Scroller;
            if (sv != null)
            {
                var yIn = p.Y - sv.Offset.Y;
                if (yIn < 30) sv.Offset = new Vector(sv.Offset.X, Math.Max(0, sv.Offset.Y - 12));
                else if (yIn > sv.Viewport.Height - 30) sv.Offset = new Vector(sv.Offset.X, sv.Offset.Y + 12);
            }
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pressIndex < 0) return;
        e.Pointer.Capture(null);
        int i = _pressIndex;
        _pressIndex = -1;

        if (_dragging)
        {
            _dragging = false;
            var at = _insertAt;
            _insertAt = -1;
            InvalidateVisual();
            if (_s != null && at >= 0) MoveSelectedTo(at);
            return;
        }

        if (_pressMods.HasFlag(KeyModifiers.Control))
        {
            if (!_sel.Remove(i)) _sel.Add(i);
            _anchor = i;
        }
        else if (_pressMods.HasFlag(KeyModifiers.Shift) && _anchor >= 0)
        {
            _sel.Clear();
            for (int k = Math.Min(_anchor, i); k <= Math.Max(_anchor, i); k++) _sel.Add(k);
        }
        else
        {
            _sel.Clear(); _sel.Add(i); _anchor = i;
        }
        InvalidateVisual();
        SelectionChanged?.Invoke();
        PageActivated?.Invoke(i);
    }

    void MoveSelectedTo(int insertAt)
    {
        if (_s == null || _sel.Count == 0) return;
        var order = _s.Order;
        var moving = _sel.Where(i => i < order.Count).ToList();
        var rest = new List<int>();
        int before = 0;
        for (int i = 0; i < order.Count; i++)
        {
            if (_sel.Contains(i)) continue;
            if (i < insertAt) before++;
            rest.Add(order[i]);
        }
        var newOrder = new List<int>(rest);
        newOrder.InsertRange(before, moving.Select(i => order[i]));
        var newSel = Enumerable.Range(before, moving.Count).ToList();
        MoveRequested?.Invoke(newOrder, newSel);
    }

    public void SelectAll()
    {
        _sel.Clear();
        for (int i = 0; i < _tops.Length; i++) _sel.Add(i);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void ScrolledOrResized() => InvalidateVisual();
}
