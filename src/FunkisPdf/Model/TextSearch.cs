using Avalonia;
using FunkisPdf.Pdf;

namespace FunkisPdf.Model;

/// <summary>A hit: source page and one box per line of text, in page coordinates.</summary>
public sealed record SearchHit(int Page, Rect[] Rects)
{
    public Rect Bounds => Rects.Aggregate((a, b) => a.Union(b));
}

/// <summary>Searches the document's text. Each page's text is read once and kept.</summary>
public sealed class TextSearch(PdfDoc doc)
{
    readonly Dictionary<int, (string Text, Rect[] Boxes)> _pages = new();

    /// <summary>Forget pages whose coordinates have changed (e.g. after rotation).</summary>
    public void Forget(IEnumerable<int> pages) { lock (_pages) foreach (var p in pages) _pages.Remove(p); }

    (string Text, Rect[] Boxes) Page(int p)
    {
        lock (_pages) if (_pages.TryGetValue(p, out var t)) return t;
        var r = doc.GetTextBoxes(p);
        // Line breaks become spaces (same length, so indices and boxes still match).
        r.Text = r.Text.Replace('\r', ' ').Replace('\n', ' ');
        lock (_pages) _pages[p] = r;
        return r;
    }

    /// <summary>All hits, in the order the pages are shown. Case-insensitive.</summary>
    public List<SearchHit> Find(string query, IReadOnlyList<int> order, CancellationToken ct)
    {
        var hits = new List<SearchHit>();
        query = query.Trim();
        if (query.Length == 0) return hits;
        foreach (var src in order)
        {
            ct.ThrowIfCancellationRequested();
            var (text, boxes) = Page(src);
            int i = 0;
            while (i < text.Length && (i = text.IndexOf(query, i, StringComparison.CurrentCultureIgnoreCase)) >= 0)
            {
                var rects = Rects(boxes, i, query.Length);
                if (rects.Length > 0) hits.Add(new SearchHit(src, rects));
                i += query.Length;
            }
        }
        return hits;
    }

    /// <summary>Merges the character boxes into one box per line.</summary>
    static Rect[] Rects(Rect[] boxes, int start, int len)
    {
        var res = new List<Rect>();
        Rect? cur = null;
        for (int k = start; k < Math.Min(start + len, boxes.Length); k++)
        {
            var b = boxes[k];
            if (b.Width <= 0 || b.Height <= 0) continue; // spaces etc.
            if (cur is Rect c)
            {
                // Same line if the boxes overlap vertically (horizontal text) or horizontally (vertical text).
                bool sameLine = Math.Min(c.Bottom, b.Bottom) - Math.Max(c.Top, b.Top) > Math.Min(c.Height, b.Height) * 0.4
                             || Math.Min(c.Right, b.Right) - Math.Max(c.Left, b.Left) > Math.Min(c.Width, b.Width) * 0.4;
                if (sameLine) { cur = c.Union(b); continue; }
                res.Add(c);
            }
            cur = b;
        }
        if (cur is Rect last) res.Add(last);
        return res.Select(r => r.Inflate(0.8)).ToArray();
    }
}
