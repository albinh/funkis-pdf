using System.Globalization;
using System.Text;

namespace FunkisPdf.Tests;

/// <summary>
/// Writes small, made-up PDFs for the tests, so they can run anywhere (CI included) without real drawings.
///
/// plan.pdf – 4 pages, with bookmarks:
///   1. A3 landscape floor plan, title block "Scale 1:100 (A1)"  -> guessed scale 1:200 (printed at A3)
///   2. A3 landscape floor plan, title block "Scale 1:50"        -> 1:50
///   3. A3 landscape page with /Rotate 90, "Scale 1:20"          -> 1:20, shown as portrait
///   4. A4 portrait notes page, no scale
///   "Carport" occurs 4 times: once on page 1, twice on page 2, once on page 3.
/// other.pdf – 2 A4 portrait pages, a different document (for browsing and external changes).
/// </summary>
public static class TestPdf
{
    public const string SearchWord = "carport";
    public const int SearchHits = 4;
    public static readonly int[] SearchPages = [0, 1, 2];
    public const int PlanPages = 4;
    public const int OtherPages = 2;
    /// <summary>Expected best scale guess per page of plan.pdf (null = none).</summary>
    public static readonly int?[] PlanScales = [200, 50, 20, null];

    const double A3W = 1190.55, A3H = 841.89, A4W = 595.28, A4H = 841.89;

    public static (string Plan, string Other) Write(string dir)
    {
        Directory.CreateDirectory(dir);
        var plan = Path.Combine(dir, "plan.pdf");
        var other = Path.Combine(dir, "other.pdf");
        File.WriteAllBytes(plan, PlanBytes());
        File.WriteAllBytes(other, OtherBytes());
        return (plan, other);
    }

    public static byte[] PlanBytes()
    {
        var p1 = new Page(A3W, A3H);
        p1.Frame();
        p1.FloorPlan(220, 220, 560, 380);
        p1.Text(560, 330, 14, "Carport");
        p1.Text(300, 470, 14, "Kitchen");
        p1.TitleBlock("Test house", "Plan, ground floor", "Scale 1:100 (A1)", "A-101");

        var p2 = new Page(A3W, A3H);
        p2.Frame();
        p2.FloorPlan(300, 260, 480, 320);
        p2.Text(340, 300, 14, "Carport");
        p2.Text(560, 480, 11, "carport roof, see detail");
        p2.TitleBlock("Test house", "Plan, upper floor", "Scale 1:50", "A-102");

        var p3 = new Page(A3W, A3H, rotate: 90);
        p3.Frame();
        p3.FloorPlan(250, 250, 400, 300);
        p3.Text(300, 300, 14, "Carport");
        p3.TitleBlock("Test house", "Section A-A", "Scale 1:20", "A-201");

        var p4 = new Page(A4W, A4H);
        p4.Text(60, 760, 20, "Notes");
        p4.Text(60, 720, 11, "This page has text but no drawing and no scale.");
        p4.Text(60, 700, 11, "It is used to test pages without a scale.");

        return Build([p1, p2, p3, p4], [("Ground floor", 0), ("Upper floor", 1), ("Section", 2)]);
    }

    public static byte[] OtherBytes()
    {
        var p1 = new Page(A4W, A4H);
        p1.Frame();
        p1.FloorPlan(120, 300, 360, 300);
        p1.Text(60, 780, 20, "Other document");
        p1.Text(400, 60, 10, "Scale 1:10");
        var p2 = new Page(A4W, A4H);
        p2.Text(60, 780, 14, "Second page");
        return Build([p1, p2], []);
    }

    sealed class Page(double w, double h, int rotate = 0)
    {
        public readonly double W = w, H = h;
        public readonly int Rotate = rotate;
        public readonly StringBuilder C = new("0.6 w 0 0 0 RG\n");

        void Add(FormattableString s) => C.Append(FormattableString.Invariant(s)).Append('\n');

        public void Line(double x0, double y0, double x1, double y1) => Add($"{x0:0.##} {y0:0.##} m {x1:0.##} {y1:0.##} l S");

        public void Rect(double x, double y, double w, double h) =>
            Add($"{x:0.##} {y:0.##} m {x + w:0.##} {y:0.##} l {x + w:0.##} {y + h:0.##} l {x:0.##} {y + h:0.##} l h S");

        /// <summary>Quarter circle (a door swing), as one Bézier curve.</summary>
        public void Arc(double cx, double cy, double r)
        {
            const double k = 0.5523;
            Add($"{cx + r:0.##} {cy:0.##} m {cx + r:0.##} {cy + k * r:0.##} {cx + k * r:0.##} {cy + r:0.##} {cx:0.##} {cy + r:0.##} c S");
        }

        public void Text(double x, double y, double size, string s)
        {
            var esc = s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            Add($"BT /F1 {size:0.##} Tf {x:0.##} {y:0.##} Td ({esc}) Tj ET");
        }

        public void Frame() => Rect(20, 20, W - 40, H - 40);

        /// <summary>Outer walls, two inner walls and a door swing.</summary>
        public void FloorPlan(double x, double y, double w, double h)
        {
            Add($"1.6 w");
            Rect(x, y, w, h);
            Add($"0.8 w");
            Line(x + w * 0.5, y, x + w * 0.5, y + h);
            Line(x, y + h * 0.55, x + w * 0.5, y + h * 0.55);
            Add($"0.4 w");
            Arc(x + w * 0.5, y + h * 0.2, h * 0.15);
            Add($"0.6 w");
        }

        public void TitleBlock(string project, string title, string scale, string number)
        {
            double x = W - 320, y = 20;
            Rect(x, y, 300, 120);
            Line(x, y + 30, x + 300, y + 30);
            Text(x + 10, y + 95, 11, "Project: " + project);
            Text(x + 10, y + 75, 11, title);
            Text(x + 10, y + 50, 11, scale);
            Text(x + 10, y + 10, 12, number);
        }
    }

    static byte[] Build(Page[] pages, (string Title, int Page)[] outline)
    {
        var b = new Builder();
        int catalog = b.Reserve(), tree = b.Reserve();
        int font = b.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var pageIds = new List<int>();
        foreach (var p in pages)
        {
            int content = b.Stream(p.C.ToString());
            var rot = p.Rotate != 0 ? $" /Rotate {p.Rotate}" : "";
            pageIds.Add(b.Add(FormattableString.Invariant(
                $"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 {p.W:0.##} {p.H:0.##}]{rot} /Resources << /Font << /F1 {font} 0 R >> >> /Contents {content} 0 R >>")));
        }
        b.Set(tree, $"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(i => i + " 0 R"))}] /Count {pages.Length} >>");

        var outlines = "";
        if (outline.Length > 0)
        {
            int root = b.Reserve();
            var ids = outline.Select(_ => b.Reserve()).ToArray();
            for (int i = 0; i < ids.Length; i++)
            {
                var prev = i > 0 ? $" /Prev {ids[i - 1]} 0 R" : "";
                var next = i < ids.Length - 1 ? $" /Next {ids[i + 1]} 0 R" : "";
                b.Set(ids[i], $"<< /Title ({outline[i].Title}) /Parent {root} 0 R /Dest [{pageIds[outline[i].Page]} 0 R /Fit]{prev}{next} >>");
            }
            b.Set(root, $"<< /Type /Outlines /First {ids[0]} 0 R /Last {ids[^1]} 0 R /Count {ids.Length} >>");
            outlines = $" /Outlines {root} 0 R /PageMode /UseOutlines";
        }
        b.Set(catalog, $"<< /Type /Catalog /Pages {tree} 0 R{outlines} >>");
        return b.Build(catalog);
    }

    sealed class Builder
    {
        readonly List<string?> _objs = [];
        public int Reserve() { _objs.Add(null); return _objs.Count; }
        public void Set(int id, string body) => _objs[id - 1] = body;
        public int Add(string body) { var id = Reserve(); Set(id, body); return id; }
        public int Stream(string content) => Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");

        public byte[] Build(int root)
        {
            // Latin-1: one byte per character, so string lengths are byte offsets.
            var sb = new StringBuilder("%PDF-1.7\n%âãÏÓ\n");
            var offsets = new List<int>();
            for (int i = 0; i < _objs.Count; i++)
            {
                offsets.Add(sb.Length);
                sb.Append($"{i + 1} 0 obj\n{_objs[i]}\nendobj\n");
            }
            int xref = sb.Length;
            sb.Append($"xref\n0 {_objs.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            sb.Append($"trailer\n<< /Size {_objs.Count + 1} /Root {root} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return Encoding.Latin1.GetBytes(sb.ToString());
        }
    }
}
