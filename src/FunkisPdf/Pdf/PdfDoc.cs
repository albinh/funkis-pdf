using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using static FunkisPdf.Pdf.Native;

namespace FunkisPdf.Pdf;

public sealed class PdfException(string message) : Exception(message);

/// <summary>
/// A PDF document loaded from memory. The file on disk is never kept open.
/// PDFium is not thread-safe, so every call goes through the lock <see cref="Sync"/>.
/// Page coordinates: points (1/72 inch), origin top left, y down, page rotation included.
/// </summary>
public sealed unsafe class PdfDoc : IDisposable
{
    public static readonly object Sync = new();
    static bool _initialized;

    readonly byte[] _bytes;
    GCHandle _pin;
    IntPtr _doc;
    readonly Dictionary<int, IntPtr> _pages = new();
    readonly LinkedList<int> _pageLru = new();
    const int MaxOpenPages = 6;

    public int PageCount { get; }
    public Size[] PageSizes { get; }
    public byte[] Bytes => _bytes;

    PdfDoc(byte[] bytes)
    {
        _bytes = bytes;
        _pin = GCHandle.Alloc(_bytes, GCHandleType.Pinned);
        _doc = FPDF_LoadMemDocument64((void*)_pin.AddrOfPinnedObject(), (nuint)_bytes.Length, IntPtr.Zero);
        if (_doc == IntPtr.Zero)
        {
            var err = FPDF_GetLastError().Value;
            _pin.Free();
            throw new PdfException(err switch
            {
                3 => L.T("The file is not a valid PDF (or has not finished being written)."),
                4 => L.T("The PDF is password protected."),
                5 => L.T("The PDF uses an unsupported security handler."),
                _ => L.F("Could not read the PDF (error {0}).", err),
            });
        }
        PageCount = FPDF_GetPageCount(_doc);
        if (PageCount <= 0)
        {
            // Happens with damaged files: everything else (rotate, move, measure) assumes at least one page.
            FPDF_CloseDocument(_doc);
            _doc = IntPtr.Zero;
            _pin.Free();
            throw new PdfException(L.T("The PDF has no pages (it may be damaged)."));
        }
        PageSizes = new Size[PageCount];
        for (int i = 0; i < PageCount; i++)
        {
            FS_SIZEF s;
            FPDF_GetPageSizeByIndexF(_doc, i, &s);
            PageSizes[i] = new Size(s.width, s.height);
        }
    }

    public static PdfDoc Load(byte[] bytes)
    {
        lock (Sync)
        {
            if (!_initialized) { FPDF_InitLibrary(); _initialized = true; }
            return new PdfDoc(bytes);
        }
    }

    /// <summary>The page, or IntPtr.Zero if PDFium can't read it (a damaged page tree). Shown as a blank page.</summary>
    IntPtr TryGetPage(int index)
    {
        if (_pages.TryGetValue(index, out var p))
        {
            _pageLru.Remove(index);
            _pageLru.AddFirst(index);
            return p;
        }
        p = FPDF_LoadPage(_doc, index);
        if (p == IntPtr.Zero) return IntPtr.Zero;
        _pages[index] = p;
        _pageLru.AddFirst(index);
        while (_pageLru.Count > MaxOpenPages)
        {
            var last = _pageLru.Last!.Value;
            _pageLru.RemoveLast();
            FPDF_ClosePage(_pages[last]);
            _pages.Remove(last);
        }
        return p;
    }

    readonly Dictionary<int, int> _origRotation = new();

    /// <summary>
    /// Turns a page in memory: <paramref name="quarterTurns"/> quarter turns clockwise on top of the file's own rotation.
    /// Kept when the document is saved. Updates <see cref="PageSizes"/>.
    /// </summary>
    public void SetExtraRotation(int page, int quarterTurns)
    {
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return;
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return;
            if (!_origRotation.TryGetValue(page, out var orig))
                _origRotation[page] = orig = FPDFPage_GetRotation(p);
            FPDFPage_SetRotation(p, ((orig + quarterTurns) % 4 + 4) % 4);
            FS_SIZEF s;
            FPDF_GetPageSizeByIndexF(_doc, page, &s);
            PageSizes[page] = new Size(s.width, s.height);
        }
    }

    /// <summary>Renders part of a page. (x0,y0) in points, scale in pixels per point. Returns BGRA (premultiplied, opaque).</summary>
    public byte[]? Render(int page, double scale, double x0, double y0, int w, int h)
    {
        if (w <= 0 || h <= 0) return null;
        var buf = new byte[w * h * 4];
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return null;
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return null;
            fixed (byte* b = buf)
            {
                var bmp = FPDFBitmap_CreateEx(w, h, FPDFBitmap_BGRA, b, w * 4);
                if (bmp == IntPtr.Zero) return null;
                FPDFBitmap_FillRect(bmp, 0, 0, w, h, new CULong(0xFFFFFFFF));
                var m = new FS_MATRIX { a = (float)scale, d = (float)scale, e = (float)(-x0 * scale), f = (float)(-y0 * scale) };
                var clip = new FS_RECTF { left = 0, top = 0, right = w, bottom = h };
                FPDF_RenderPageBitmapWithMatrix(bmp, p, &m, &clip, FPDF_ANNOT);
                FPDFBitmap_Destroy(bmp);
            }
        }
        return buf;
    }

    /// <summary>
    /// A fingerprint of what is on the page: size, rotation, the text, and the type and position of every
    /// object on it. Two pages with the same fingerprint show the same thing. Used to follow pages when the
    /// file is changed by another program, so measurements never end up on a different drawing.
    /// Only comparable within this process.
    /// </summary>
    public int PageFingerprint(int page)
    {
        lock (Sync)
        {
            var h = new HashCode();
            if (_doc == IntPtr.Zero) return 0;
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return -1;
            h.Add(Math.Round(PageSizes[page].Width, 2));
            h.Add(Math.Round(PageSizes[page].Height, 2));
            h.Add(FPDFPage_GetRotation(p));
            int n = FPDFPage_CountObjects(p);
            h.Add(n);
            for (int i = 0; i < n; i++)
            {
                var o = FPDFPage_GetObject(p, i);
                h.Add(FPDFPageObj_GetType(o));
                float l, b, r, t;
                if (FPDFPageObj_GetBounds(o, &l, &b, &r, &t) != 0)
                {
                    h.Add(MathF.Round(l, 2)); h.Add(MathF.Round(b, 2));
                    h.Add(MathF.Round(r, 2)); h.Add(MathF.Round(t, 2));
                }
            }
            var tp = FPDFText_LoadPage(p);
            if (tp != IntPtr.Zero)
            {
                try
                {
                    int c = FPDFText_CountChars(tp);
                    if (c > 0)
                    {
                        var buf = new ushort[c + 1];
                        fixed (ushort* bp = buf) FPDFText_GetText(tp, 0, c, bp);
                        h.Add(new string(MemoryMarshal.Cast<ushort, char>(buf.AsSpan(0, c))));
                    }
                }
                finally { FPDFText_ClosePage(tp); }
            }
            return h.ToHashCode();
        }
    }

    /// <summary>The page's text and each character's position, normalised 0..1 in display orientation (0,0 = top left).</summary>
    public (string Text, float[] X, float[] Y) GetPageText(int page)
    {
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return ("", [], []);
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return ("", [], []);
            var tp = FPDFText_LoadPage(p);
            if (tp == IntPtr.Zero) return ("", [], []);
            try
            {
                int n = FPDFText_CountChars(tp);
                if (n <= 0) return ("", [], []);
                var buf = new ushort[n + 1];
                fixed (ushort* b = buf) FPDFText_GetText(tp, 0, n, b);
                var text = new string(MemoryMarshal.Cast<ushort, char>(buf.AsSpan(0, n)));
                var xs = new float[n];
                var ys = new float[n];
                const int R = 10000;
                for (int i = 0; i < n; i++)
                {
                    double l, r, bo, t;
                    if (FPDFText_GetCharBox(tp, i, &l, &r, &bo, &t) == 0) { xs[i] = ys[i] = -1; continue; }
                    int dx, dy;
                    FPDF_PageToDevice(p, 0, 0, R, R, 0, (l + r) / 2, (bo + t) / 2, &dx, &dy);
                    xs[i] = dx / (float)R;
                    ys[i] = dy / (float)R;
                }
                return (text, xs, ys);
            }
            finally { FPDFText_ClosePage(tp); }
        }
    }

    /// <summary>The page's text and each character's box in page coordinates (points, y down, rotation included).</summary>
    public (string Text, Rect[] Boxes) GetTextBoxes(int page)
    {
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return ("", []);
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return ("", []);
            var tp = FPDFText_LoadPage(p);
            if (tp == IntPtr.Zero) return ("", []);
            try
            {
                int n = FPDFText_CountChars(tp);
                if (n <= 0) return ("", []);
                var buf = new ushort[n + 1];
                fixed (ushort* b = buf) FPDFText_GetText(tp, 0, n, b);
                var text = new string(MemoryMarshal.Cast<ushort, char>(buf.AsSpan(0, n)));
                var m = PageMatrix(p, page);
                var boxes = new Rect[n];
                for (int i = 0; i < n; i++)
                {
                    double l, r, bo, t;
                    if (FPDFText_GetCharBox(tp, i, &l, &r, &bo, &t) == 0) continue;
                    var a = m.Transform(new Point(l, bo));
                    var c = m.Transform(new Point(r, t));
                    boxes[i] = new Rect(a, c).Normalize();
                }
                return (text, boxes);
            }
            finally { FPDFText_ClosePage(tp); }
        }
    }

    /// <summary>Affine map from PDF user space to our page coordinates, derived from three points.</summary>
    Matrix PageMatrix(IntPtr p, int page)
    {
        var size = PageSizes[page];
        const int S = 64;
        int W = (int)Math.Round(size.Width * S), H = (int)Math.Round(size.Height * S);
        int ox, oy, ux, uy, vx, vy;
        FPDF_PageToDevice(p, 0, 0, W, H, 0, 0, 0, &ox, &oy);
        FPDF_PageToDevice(p, 0, 0, W, H, 0, 1000, 0, &ux, &uy);
        FPDF_PageToDevice(p, 0, 0, W, H, 0, 0, 1000, &vx, &vy);
        return new Matrix(
            (ux - ox) / (1000.0 * S), (uy - oy) / (1000.0 * S),
            (vx - ox) / (1000.0 * S), (vy - oy) / (1000.0 * S),
            ox / (double)S, oy / (double)S);
    }

    /// <summary>
    /// All line segments on the page (vector graphics), in page coordinates: x0,y0,x1,y1 in sequence.
    /// Curves are split into short straight pieces. Used for snapping when measuring.
    /// </summary>
    public float[] GetLineSegments(int page, int maxSegments = 2_000_000)
    {
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return [];
            var p = TryGetPage(page);
            if (p == IntPtr.Zero) return [];

            // Affine map from PDF user space to our page coordinates (y down, rotation included),
            // derived from three points via FPDF_PageToDevice at high resolution.
            var size = PageSizes[page];
            const int S = 64;
            int W = (int)Math.Round(size.Width * S), H = (int)Math.Round(size.Height * S);
            int ox, oy, ux, uy, vx, vy;
            FPDF_PageToDevice(p, 0, 0, W, H, 0, 0, 0, &ox, &oy);
            FPDF_PageToDevice(p, 0, 0, W, H, 0, 1000, 0, &ux, &uy);
            FPDF_PageToDevice(p, 0, 0, W, H, 0, 0, 1000, &vx, &vy);
            var toPage = new Matrix(
                (ux - ox) / (1000.0 * S), (uy - oy) / (1000.0 * S),
                (vx - ox) / (1000.0 * S), (vy - oy) / (1000.0 * S),
                ox / (double)S, oy / (double)S);

            var segs = new List<float>(4096);
            int n = FPDFPage_CountObjects(p);
            for (int i = 0; i < n && segs.Count < maxSegments * 4; i++)
                CollectObject(FPDFPage_GetObject(p, i), toPage, segs, 0, maxSegments * 4);
            return segs.ToArray();
        }
    }

    static Matrix ObjMatrix(IntPtr obj)
    {
        FS_MATRIX m;
        if (FPDFPageObj_GetMatrix(obj, &m) == 0) return Matrix.Identity;
        return new Matrix(m.a, m.b, m.c, m.d, m.e, m.f);
    }

    static void CollectObject(IntPtr obj, Matrix parent, List<float> segs, int depth, int max)
    {
        if (obj == IntPtr.Zero || depth > 12) return;
        int type = FPDFPageObj_GetType(obj);
        if (type == FPDF_PAGEOBJ_FORM)
        {
            var m = ObjMatrix(obj) * parent;
            int n = FPDFFormObj_CountObjects(obj);
            for (int i = 0; i < n && segs.Count < max; i++)
                CollectObject(FPDFFormObj_GetObject(obj, new CULong((uint)i)), m, segs, depth + 1, max);
            return;
        }
        if (type != FPDF_PAGEOBJ_PATH) return;

        var mat = ObjMatrix(obj) * parent;
        int count = FPDFPath_CountSegments(obj);
        Point cur = default, start = default;
        bool has = false;
        Span<Point> bez = stackalloc Point[3];
        int bezN = 0;
        for (int i = 0; i < count && segs.Count < max; i++)
        {
            var seg = FPDFPath_GetPathSegment(obj, i);
            float x, y;
            if (seg == IntPtr.Zero || FPDFPathSegment_GetPoint(seg, &x, &y) == 0) continue;
            var pt = mat.Transform(new Point(x, y));
            switch (FPDFPathSegment_GetType(seg))
            {
                case FPDF_SEGMENT_MOVETO:
                    cur = start = pt; has = true; bezN = 0;
                    break;
                case FPDF_SEGMENT_LINETO:
                    if (has) Add(segs, cur, pt);
                    cur = pt; has = true;
                    break;
                case FPDF_SEGMENT_BEZIERTO:
                    bez[bezN++] = pt;
                    if (bezN == 3)
                    {
                        if (has) Flatten(segs, cur, bez[0], bez[1], bez[2]);
                        cur = bez[2]; has = true; bezN = 0;
                    }
                    break;
            }
            if (FPDFPathSegment_GetClose(seg) != 0 && has)
            {
                Add(segs, cur, start);
                cur = start;
            }
        }
    }

    static void Add(List<float> segs, Point a, Point b)
    {
        if (Math.Abs(a.X - b.X) < 1e-3 && Math.Abs(a.Y - b.Y) < 1e-3) return;
        segs.Add((float)a.X); segs.Add((float)a.Y); segs.Add((float)b.X); segs.Add((float)b.Y);
    }

    static void Flatten(List<float> segs, Point p0, Point p1, Point p2, Point p3)
    {
        // Number of pieces from the curve's approximate length (the control polygon).
        double len = Dist(p0, p1) + Dist(p1, p2) + Dist(p2, p3);
        int n = Math.Clamp((int)(len / 3), 2, 24);
        var prev = p0;
        for (int i = 1; i <= n; i++)
        {
            double t = i / (double)n, u = 1 - t;
            var q = new Point(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
            Add(segs, prev, q);
            prev = q;
        }
    }

    static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// Saves the original file with changed page order, deleted pages and rotation. The changes are made in a
    /// fresh copy of the original (not in a new document), so bookmarks, forms and links are kept.
    /// </summary>
    public byte[] SaveEdited(IReadOnlyList<int> order, IReadOnlyList<int> extraRotation)
    {
        lock (Sync)
        {
            fixed (byte* src = _bytes)
            {
                var d = FPDF_LoadMemDocument64(src, (nuint)_bytes.Length, IntPtr.Zero);
                if (d == IntPtr.Zero) throw new PdfException(L.T("Could not read the original."));
                try
                {
                    int n = FPDF_GetPageCount(d);
                    for (int i = 0; i < n; i++)
                    {
                        int r = i < extraRotation.Count ? extraRotation[i] : 0;
                        if (r == 0) continue;
                        var pg = FPDF_LoadPage(d, i);
                        if (pg == IntPtr.Zero) throw new PdfException(L.F("Could not read page {0}.", i + 1));
                        FPDFPage_SetRotation(pg, ((FPDFPage_GetRotation(pg) + r) % 4 + 4) % 4);
                        FPDF_ClosePage(pg);
                    }
                    var keep = new HashSet<int>(order);
                    for (int i = n - 1; i >= 0; i--) if (!keep.Contains(i)) FPDFPage_Delete(d, i);
                    // The remaining pages are in their original relative order: index = place among those kept.
                    var kept = keep.OrderBy(x => x).ToList();
                    var idx = order.Select(x => kept.IndexOf(x)).ToArray();
                    if (!idx.Select((v, k) => v == k).All(b => b))
                        fixed (int* pi = idx)
                            if (FPDF_MovePages(d, pi, new CULong((uint)idx.Length), 0) == 0)
                                throw new PdfException(L.T("Could not move the pages."));

                    var ms = new MemoryStream(_bytes.Length);
                    var h = GCHandle.Alloc(ms);
                    try
                    {
                        var fw = new FileWrite { Version = 1, WriteBlock = &WriteBlock, State = GCHandle.ToIntPtr(h) };
                        if (FPDF_SaveAsCopy(d, &fw, new CULong(FPDF_NO_INCREMENTAL)) == 0)
                            throw new PdfException(L.T("Could not save the PDF."));
                    }
                    finally { h.Free(); }
                    return ms.ToArray();
                }
                finally { FPDF_CloseDocument(d); }
            }
        }
    }

    [UnmanagedCallersOnly]
    static int WriteBlock(FileWrite* self, void* data, CULong size)
    {
        try
        {
            var ms = (MemoryStream)GCHandle.FromIntPtr(self->State).Target!;
            ms.Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
            return 1;
        }
        catch { return 0; }
    }

    public void Dispose()
    {
        lock (Sync)
        {
            if (_doc == IntPtr.Zero) return;
            foreach (var p in _pages.Values) FPDF_ClosePage(p);
            _pages.Clear();
            _pageLru.Clear();
            FPDF_CloseDocument(_doc);
            _doc = IntPtr.Zero;
            _pin.Free();
        }
    }
}
