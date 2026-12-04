using System.Text.RegularExpressions;

namespace FunkisPdf.Pdf;

public sealed record ScaleCandidate(int N, string Reason, double Score);

/// <summary>
/// Guesses the drawing scale from the page's text: "1:100", "Scale 1:50" etc.
/// Hits at the bottom right (the title block) weigh most. If the text states a paper size
/// (e.g. "A1") that doesn't match the page's real size, the scale is recalculated.
/// </summary>
public static partial class ScaleGuesser
{
    // "Scale" in the languages drawings are likely to be in.
    static readonly string[] ScaleWords = ["skala", "scale", "maßstab", "massstab", "échelle", "echelle", "escala", "schaal", "målestok", "mittakaava"];

    public const double MmPerPoint = 25.4 / 72.0;

    static readonly int[] Nice = [1, 2, 5, 10, 20, 25, 50, 75, 100, 150, 200, 250, 300, 400, 500, 750, 1000, 1500, 2000, 2500, 5000, 10000];
    static readonly double[] ALongMm = [1189, 841, 594, 420, 297];

    [GeneratedRegex(@"(?<![\d.,:])1\s?:\s?(\d{1,5})(?![\d])(?![.,:]\d)")]
    private static partial Regex ScaleRx();

    // Only unambiguous paper sizes: "(A1)", "/A1", "in A1", "A1-format". A lone "A1" is often a drawing number.
    [GeneratedRegex(@"\(\s*A([0-4])\s*\)|/\s*A([0-4])(?![0-9A-Za-z])|(?<![A-Za-zÅÄÖåäö])(?:i|in|at|im|en)\s+A([0-4])(?![0-9A-Za-z])|(?<![A-Za-z0-9])A([0-4])\s*-?\s*format", RegexOptions.IgnoreCase)]
    private static partial Regex FormatRx();

    public static int? PageFormat(double widthPt, double heightPt)
    {
        var longMm = Math.Max(widthPt, heightPt) * MmPerPoint;
        for (int i = 0; i < ALongMm.Length; i++)
            if (Math.Abs(longMm - ALongMm[i]) / ALongMm[i] < 0.03) return i;
        return null;
    }

    public static List<ScaleCandidate> Guess(string text, float[] xs, float[] ys, double pageWPt, double pageHPt)
    {
        var found = new Dictionary<int, (double Score, string Reason, int Count)>();
        if (string.IsNullOrEmpty(text)) return [];
        var pageFmt = PageFormat(pageWPt, pageHPt);
        var pageLongMm = Math.Max(pageWPt, pageHPt) * MmPerPoint;

        foreach (Match m in ScaleRx().Matches(text))
        {
            if (!int.TryParse(m.Groups[1].Value, out var n) || Array.IndexOf(Nice, n) < 0) continue;
            int pos = m.Index;
            double nx = pos < xs.Length ? xs[pos] : -1, ny = pos < ys.Length ? ys[pos] : -1;
            // The title block: the bottom edge, the right edge or the lower right quadrant.
            bool inTitleBlock = ny > 0.85 || nx > 0.85 || (nx > 0.55 && ny > 0.55);
            double score = nx >= 0 ? nx + ny : 0;

            var before = text.Substring(Math.Max(0, pos - 14), pos - Math.Max(0, pos - 14)).ToLowerInvariant();
            if (ScaleWords.Any(before.Contains)) score += 0.6;

            int nEff = n;
            string reason = inTitleBlock ? L.T("Found in the title block") : L.T("Found on the page");

            // Paper size near the scale text, e.g. "1:100 (A1)" or "A1  1:100".
            int ws = Math.Max(0, pos - 25), we = Math.Min(text.Length, m.Index + m.Length + 25);
            var fm = FormatRx().Matches(text.Substring(ws, we - ws))
                .OrderBy(f => Math.Abs(ws + f.Index - pos)).FirstOrDefault();
            if (fm != null && pageFmt is int pf)
            {
                var digit = fm.Groups.Values.Skip(1).First(g => g.Success).Value;
                int tf = digit[0] - '0';
                if (tf != pf)
                {
                    double exact = n * ALongMm[tf] / pageLongMm;
                    nEff = RoundNice(exact);
                    reason = L.F("1:{0} at A{1}, page is printed at A{2}", n, tf, pf);
                }
            }

            if (found.TryGetValue(nEff, out var prev))
                found[nEff] = (Math.Max(prev.Score, score) + 0.15, score > prev.Score ? reason : prev.Reason, prev.Count + 1);
            else
                found[nEff] = (score, reason, 1);
        }

        return found.Select(kv => new ScaleCandidate(kv.Key, kv.Value.Reason, kv.Value.Score))
                    .OrderByDescending(c => c.Score).ToList();
    }

    static int RoundNice(double x)
    {
        foreach (var n in Nice)
            if (Math.Abs(n - x) / n < 0.03) return n;
        return (int)Math.Round(x);
    }
}
