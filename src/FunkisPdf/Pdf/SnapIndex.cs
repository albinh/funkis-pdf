using Avalonia;

namespace FunkisPdf.Pdf;

public enum SnapKind { None, Endpoint, Intersection, Midpoint, Perpendicular, OnLine, Finish, Close }

public readonly record struct Snap(SnapKind Kind, Point Point)
{
    public string Label => Kind switch
    {
        SnapKind.Endpoint => L.T("Endpoint"),
        SnapKind.Intersection => L.T("Intersection"),
        SnapKind.Midpoint => L.T("Midpoint"),
        SnapKind.Perpendicular => L.T("Perpendicular"),
        SnapKind.OnLine => L.T("On line"),
        SnapKind.Finish => L.T("Finish"),
        SnapKind.Close => L.T("Close area"),
        _ => "",
    };
}

/// <summary>
/// The line segments of a page in a grid, for fast lookup of snap points near the cursor.
/// All coordinates are page coordinates (points).
/// </summary>
public sealed class SnapIndex
{
    readonly float[] _s;           // x0,y0,x1,y1 per segment
    readonly double _cell;
    readonly Dictionary<long, List<int>> _grid = new();
    readonly int[] _stamp;
    int _query;
    // true if the segment end is just a joint in a smooth chain (a curve split into straight pieces) – not a real endpoint.
    readonly bool[] _smoothA, _smoothB;

    public int SegmentCount => _s.Length / 4;

    public SnapIndex(float[] segments, double cellSize = 24)
    {
        _s = segments;
        _cell = cellSize;
        _stamp = new int[SegmentCount];
        _smoothA = new bool[SegmentCount];
        _smoothB = new bool[SegmentCount];
        for (int i = 0; i < SegmentCount; i++) Insert(i);
        MarkSmoothJoints();
    }

    /// <summary>
    /// A point where exactly two segments meet and continue almost straight on (under 30° off) is a joint,
    /// e.g. inside a door swing exported as many short strokes. Such points must not become endpoints.
    /// </summary>
    void MarkSmoothJoints()
    {
        var ends = new Dictionary<(long, long), List<int>>(); // value: segment*2 + (0 = A, 1 = B)
        static long Q(double v) => (long)Math.Round(v * 100); // 0.01 pt
        for (int i = 0; i < SegmentCount; i++)
        {
            Add((Q(_s[i * 4]), Q(_s[i * 4 + 1])), i * 2);
            Add((Q(_s[i * 4 + 2]), Q(_s[i * 4 + 3])), i * 2 + 1);
        }
        void Add((long, long) k, int v)
        {
            if (!ends.TryGetValue(k, out var l)) ends[k] = l = new List<int>(2);
            if (l.Count < 3) l.Add(v);
        }
        var cos30 = Math.Cos(Math.PI / 6);
        foreach (var l in ends.Values)
        {
            if (l.Count != 2) continue;
            var d1 = Outgoing(l[0]); var d2 = Outgoing(l[1]);
            // The directions out from the point should be almost opposite.
            if (d1.X * d2.X + d1.Y * d2.Y < -cos30)
            {
                foreach (var e in l) { if ((e & 1) == 0) _smoothA[e >> 1] = true; else _smoothB[e >> 1] = true; }
            }
        }
    }

    Vector Outgoing(int end)
    {
        int i = end >> 1;
        var a = A(i); var b = B(i);
        var v = (end & 1) == 0 ? b - a : a - b;
        var len = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        return len < 1e-9 ? default : v / len;
    }

    static long Key(int cx, int cy) => ((long)cx << 32) ^ (uint)cy;

    void Insert(int i)
    {
        double x0 = _s[i * 4], y0 = _s[i * 4 + 1], x1 = _s[i * 4 + 2], y1 = _s[i * 4 + 3];
        var len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        int steps = Math.Max(1, (int)Math.Ceiling(len / (_cell * 0.5)));
        long last = long.MinValue;
        for (int k = 0; k <= steps; k++)
        {
            double t = k / (double)steps;
            int cx = (int)Math.Floor((x0 + (x1 - x0) * t) / _cell);
            int cy = (int)Math.Floor((y0 + (y1 - y0) * t) / _cell);
            var key = Key(cx, cy);
            if (key == last) continue;
            last = key;
            if (!_grid.TryGetValue(key, out var list)) _grid[key] = list = new List<int>(4);
            if (list.Count == 0 || list[^1] != i) list.Add(i);
        }
    }

    List<int> Near(Point p, double r, int max = 400)
    {
        var result = new List<int>();
        _query++;
        if (_query == int.MaxValue) { Array.Clear(_stamp); _query = 1; }
        int cx0 = (int)Math.Floor((p.X - r) / _cell), cx1 = (int)Math.Floor((p.X + r) / _cell);
        int cy0 = (int)Math.Floor((p.Y - r) / _cell), cy1 = (int)Math.Floor((p.Y + r) / _cell);
        for (int cx = cx0; cx <= cx1; cx++)
        for (int cy = cy0; cy <= cy1; cy++)
        {
            if (!_grid.TryGetValue(Key(cx, cy), out var list)) continue;
            foreach (var i in list)
            {
                if (_stamp[i] == _query) continue;
                _stamp[i] = _query;
                if (SegDist(p, i, out _) <= r) result.Add(i);
            }
        }
        // In very dense areas (e.g. hatching): keep the nearest.
        if (result.Count > max) result = result.OrderBy(i => SegDist(p, i, out _)).Take(max).ToList();
        return result;
    }

    Point A(int i) => new(_s[i * 4], _s[i * 4 + 1]);
    Point B(int i) => new(_s[i * 4 + 2], _s[i * 4 + 3]);

    double SegDist(Point p, int i, out Point foot)
    {
        var a = A(i); var b = B(i);
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        var l2 = dx * dx + dy * dy;
        var t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
        foot = new Point(a.X + t * dx, a.Y + t * dy);
        return D(p, foot);
    }

    static double D(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    static bool Intersect(Point a, Point b, Point c, Point d, out Point x)
    {
        x = default;
        double r1 = b.X - a.X, r2 = b.Y - a.Y, s1 = d.X - c.X, s2 = d.Y - c.Y;
        double den = r1 * s2 - r2 * s1;
        if (Math.Abs(den) < 1e-9) return false;
        double t = ((c.X - a.X) * s2 - (c.Y - a.Y) * s1) / den;
        double u = ((c.X - a.X) * r2 - (c.Y - a.Y) * r1) / den;
        const double eps = 1e-6;
        if (t < -eps || t > 1 + eps || u < -eps || u > 1 + eps) return false;
        x = new Point(a.X + t * r1, a.Y + t * r2);
        return true;
    }

    /// <summary>
    /// Best snap point within radius r. <paramref name="from"/> is the previous measurement point (for perpendicular).
    /// Endpoints and intersections win over midpoints, which win over perpendicular and "on line".
    /// </summary>
    public Snap Find(Point p, double r, Point? from)
    {
        var near = Near(p, r);
        if (near.Count == 0) return new Snap(SnapKind.None, p);

        Snap best = new(SnapKind.None, p);
        double bestScore = double.MaxValue;
        void Consider(SnapKind kind, Point q, double penalty)
        {
            var d = D(p, q);
            if (d > r) return;
            var score = d + penalty * r;
            if (score < bestScore) { bestScore = score; best = new Snap(kind, q); }
        }

        foreach (var i in near)
        {
            if (!_smoothA[i]) Consider(SnapKind.Endpoint, A(i), 0);
            if (!_smoothB[i]) Consider(SnapKind.Endpoint, B(i), 0);
        }
        // Intersections only between the nearest segments (otherwise it gets quadratically expensive).
        var close = near.Count > 60 ? near.OrderBy(i => SegDist(p, i, out _)).Take(60).ToList() : near;
        for (int a = 0; a < close.Count; a++)
        for (int b = a + 1; b < close.Count; b++)
            if (Intersect(A(close[a]), B(close[a]), A(close[b]), B(close[b]), out var x) && !IsSharedSmoothJoint(close[a], close[b], x))
                Consider(SnapKind.Intersection, x, 0.02);
        foreach (var i in near)
        {
            var a = A(i); var b = B(i);
            if (D(a, b) * 0.5 > r * 0.5) // only segments longer than the snap radius
                Consider(SnapKind.Midpoint, new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2), 0.25);
        }
        if (best.Kind != SnapKind.None) return best;

        if (from is Point f)
        {
            foreach (var i in near)
            {
                var a = A(i); var b = B(i);
                var dx = b.X - a.X; var dy = b.Y - a.Y;
                var l2 = dx * dx + dy * dy;
                if (l2 < 1e-9) continue;
                var t = ((f.X - a.X) * dx + (f.Y - a.Y) * dy) / l2;
                if (t < 0 || t > 1) continue;
                Consider(SnapKind.Perpendicular, new Point(a.X + t * dx, a.Y + t * dy), 0.1);
            }
            if (best.Kind != SnapKind.None) return best;
        }

        foreach (var i in near)
        {
            SegDist(p, i, out var foot);
            Consider(SnapKind.OnLine, foot, 0);
        }
        return best;
    }

    /// <summary>Two neighbouring segments in a smooth chain "intersect" at the joint – that is not a real intersection.</summary>
    bool IsSharedSmoothJoint(int i, int j, Point x)
    {
        const double tol = 0.02;
        bool atA_i = D(A(i), x) < tol, atB_i = D(B(i), x) < tol, atA_j = D(A(j), x) < tol, atB_j = D(B(j), x) < tol;
        return ((atA_i && _smoothA[i]) || (atB_i && _smoothB[i])) && ((atA_j && _smoothA[j]) || (atB_j && _smoothB[j]));
    }

    /// <summary>
    /// For straight lines (Shift): where does the horizontal/vertical line through <paramref name="from"/>
    /// cross a drawing line near the cursor? Returns Intersection or None.
    /// </summary>
    public Snap FindOnRay(Point p, Point from, bool horizontal, double r)
    {
        var near = Near(p, r);
        Snap best = new(SnapKind.None, p);
        double bestD = double.MaxValue;
        var far = horizontal ? new Point(p.X + (p.X >= from.X ? 1 : -1) * 1e5, from.Y) : new Point(from.X, p.Y + (p.Y >= from.Y ? 1 : -1) * 1e5);
        var back = horizontal ? new Point(from.X - (p.X >= from.X ? 1 : -1) * 1e5, from.Y) : new Point(from.X, from.Y - (p.Y >= from.Y ? 1 : -1) * 1e5);
        foreach (var i in near)
        {
            if (!Intersect(back, far, A(i), B(i), out var x)) continue;
            var d = D(p, x);
            if (d <= r && d < bestD) { bestD = d; best = new Snap(SnapKind.Intersection, x); }
        }
        return best;
    }
}
