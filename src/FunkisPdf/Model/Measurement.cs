using System.Globalization;
using Avalonia;

namespace FunkisPdf.Model;

public enum MeasureKind { Length, Area, Calibrate, Ink, Text }

public sealed class Measurement(MeasureKind kind, int page)
{
    public MeasureKind Kind { get; } = kind;
    /// <summary>Page index in the source document.</summary>
    public int Page { get; set; } = page;
    /// <summary>Points in page coordinates (points, y down).</summary>
    public List<Point> Points { get; } = [];
    /// <summary>Pen: line width. Text: font size. In points, so the sketch follows the zoom.</summary>
    public double Size { get; set; }
    /// <summary>The text of a text note (Points[0] is the top left corner).</summary>
    public string Text { get; set; } = "";
    public bool IsSketch => Kind is MeasureKind.Ink or MeasureKind.Text;

    public static double PathLength(IReadOnlyList<Point> pts, bool closed = false)
    {
        double sum = 0;
        for (int i = 1; i < pts.Count; i++) sum += Dist(pts[i - 1], pts[i]);
        if (closed && pts.Count > 2) sum += Dist(pts[^1], pts[0]);
        return sum;
    }

    public static double PolygonArea(IReadOnlyList<Point> pts)
    {
        double a = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var q = pts[(i + 1) % pts.Count];
            a += p.X * q.Y - q.X * p.Y;
        }
        return Math.Abs(a) / 2;
    }

    public static Point Centroid(IReadOnlyList<Point> pts)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var q = pts[(i + 1) % pts.Count];
            var c = p.X * q.Y - q.X * p.Y;
            a += c;
            cx += (p.X + q.X) * c;
            cy += (p.Y + q.Y) * c;
        }
        if (Math.Abs(a) < 1e-9) return new Point(pts.Average(p => p.X), pts.Average(p => p.Y));
        return new Point(cx / (3 * a), cy / (3 * a));
    }

    public static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

public static class Fmt
{
    /// <summary>Numbers follow the Windows regional format.</summary>
    public static CultureInfo C => CultureInfo.CurrentCulture;

    public static string Mm(double mm) => mm.ToString("N0", C) + " mm";
    public static string M(double mm) => (mm / 1000).ToString("N2", C) + " m";
    public static string M2(double mm2) => (mm2 / 1e6).ToString("N1", C) + " m²";
    public static string Scale(double mmPerPt) => "1:" + ScaleN(mmPerPt).ToString("0.#", C);
    public static double ScaleN(double mmPerPt) => Math.Round(mmPerPt / Pdf.ScaleGuesser.MmPerPoint, 1);
}
