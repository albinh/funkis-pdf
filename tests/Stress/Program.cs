using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using FunkisPdf.Model;
using FunkisPdf.Pdf;

// Stress test: runs everything the program does with a file on every PDF in one or more folders –
// open, render (whole page and a zoomed-in detail), text, scale guess, line segments and snapping,
// text search, and a page edit + undo on a copy. Each file runs in its own process, so a crash inside
// PDFium only stops that file. The originals are never written to.
//
// Usage: Stress <folder|file>… [--timeout 60] [--jobs N] [--out artifacts/stress]
// Exit code 0 = no crashes, hangs or wrong results. Files PDFium refuses to open (broken, password) are fine:
// the program shows a message for those.
//
// Internal: Stress --one <pdf> <work-folder> runs a single file and prints the step it is on.

if (args.Length >= 3 && args[0] == "--one") return One(args[1], args[2]);

var inputs = new List<string>();
int timeout = 60, jobs = Math.Max(1, Environment.ProcessorCount / 2);
string outDir = Path.Combine("artifacts", "stress");
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--timeout": timeout = int.Parse(args[++i]); break;
        case "--jobs": jobs = int.Parse(args[++i]); break;
        case "--out": outDir = args[++i]; break;
        default: inputs.Add(args[i]); break;
    }
}
if (inputs.Count == 0) { Console.Error.WriteLine("Usage: Stress <folder|file>… [--timeout 60] [--jobs N] [--out folder]"); return 2; }

var files = inputs.SelectMany(p => Directory.Exists(p)
        ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        : [p])
    .Order(StringComparer.OrdinalIgnoreCase).ToList();
outDir = Path.GetFullPath(outDir);
Directory.CreateDirectory(outDir);
var workRoot = Path.Combine(Path.GetTempPath(), "funkis-stress-" + Environment.ProcessId);
Console.WriteLine($"{files.Count} files, {jobs} at a time, timeout {timeout} s");

// Known problems (known-problems.txt next to the program): reported, but don't fail the run.
var knownFile = Path.Combine(AppContext.BaseDirectory, "known-problems.txt");
var known = File.Exists(knownFile)
    ? File.ReadAllLines(knownFile).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('	', 2))
        .ToDictionary(a => a[0].Trim(), a => a.Length > 1 ? a[1].Trim() : "", StringComparer.OrdinalIgnoreCase)
    : [];

var results = new ConcurrentBag<Result>();
var total = Stopwatch.StartNew();
int done = 0;
Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = jobs }, (file, _, n) =>
{
    var work = Path.Combine(workRoot, n.ToString());
    var r = RunOne(file, work, timeout);
    if (known.TryGetValue(Path.GetFileName(file), out var why))
        r = r.Kind is Kind.Crash or Kind.Hang or Kind.Error or Kind.Wrong
            ? r with { Kind = Kind.Known, Detail = $"{r.Kind}: {r.Detail} – {why}" }
            : r with { Detail = "listed in known-problems.txt but works now – remove it from the list. " + r.Detail };
    results.Add(r);
    try { Directory.Delete(work, true); } catch (Exception) { }
    var k = Interlocked.Increment(ref done);
    if (r.Kind is not (Kind.Ok or Kind.Refused or Kind.NoSave or Kind.Known) || r.Detail.StartsWith("listed in known"))
        Console.WriteLine($"  {r.Kind,-8} {Rel(file)}  [{r.Step}] {r.Detail}");
    if (k % 200 == 0) Console.WriteLine($"  … {k}/{files.Count} ({total.Elapsed.TotalSeconds:0} s)");
});
try { Directory.Delete(workRoot, true); } catch (Exception) { }

var all = results.OrderBy(r => r.File, StringComparer.OrdinalIgnoreCase).ToList();
var report = new StringBuilder();
report.AppendLine($"Funkis PDF stress test – {DateTime.Now:yyyy-MM-dd HH:mm}, {all.Count} files, {total.Elapsed.TotalSeconds:0} s");
foreach (var g in all.GroupBy(r => r.Kind).OrderBy(g => g.Key))
    report.AppendLine($"  {g.Key,-9} {g.Count()}");
foreach (var g in all.Where(r => r.Kind is not (Kind.Ok or Kind.Refused or Kind.NoSave or Kind.Slow)).GroupBy(r => r.Kind).OrderBy(g => g.Key))
{
    report.AppendLine().AppendLine($"== {g.Key} ==");
    foreach (var r in g) report.AppendLine($"{Rel(r.File)}  [{r.Step}]  {r.Detail}");
}
foreach (var r in all.Where(r => r.Detail.StartsWith("listed in known"))) report.AppendLine().AppendLine($"Note: {Rel(r.File)} {r.Detail}");
report.AppendLine().AppendLine("== Slowest ==");
foreach (var r in all.OrderByDescending(r => r.Ms).Take(15)) report.AppendLine($"{r.Ms,7} ms  {Rel(r.File)}");
report.AppendLine().AppendLine("== Page edit not saved (shown as a message in the program) ==");
foreach (var r in all.Where(r => r.Kind == Kind.NoSave)) report.AppendLine($"{Rel(r.File)}  {r.Detail}");
report.AppendLine().AppendLine("== Refused (shown as a message in the program) ==");
foreach (var g in all.Where(r => r.Kind == Kind.Refused).GroupBy(r => r.Detail).OrderByDescending(g => g.Count()))
    report.AppendLine($"{g.Count(),5}  {g.Key}");

File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
File.WriteAllLines(Path.Combine(outDir, "results.csv"),
    ["file;kind;step;ms;detail", .. all.Select(r => $"{Rel(r.File)};{r.Kind};{r.Step};{r.Ms};{r.Detail.Replace(';', ',')}")]);
Console.WriteLine();
Console.Write(report.ToString().Split("\n== Slowest")[0]);
Console.WriteLine($"Report: {Path.Combine(outDir, "report.txt")}");
return all.Any(r => r.Kind is Kind.Crash or Kind.Hang or Kind.Error or Kind.Wrong) ? 1 : 0;

string Rel(string f)
{
    foreach (var i in inputs)
        if (Directory.Exists(i) && Path.GetFullPath(f).StartsWith(Path.GetFullPath(i), StringComparison.OrdinalIgnoreCase))
            return Path.Combine(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(i))), Path.GetRelativePath(i, f));
    return Path.GetFileName(f);
}

static Result RunOne(string file, string work, int timeoutSec)
{
    Directory.CreateDirectory(work);
    var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    // Started as "dotnet Stress.dll": the child needs the dll too.
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        psi.ArgumentList.Add(typeof(Result).Assembly.Location);
    psi.ArgumentList.Add("--one"); psi.ArgumentList.Add(file); psi.ArgumentList.Add(work);
    psi.Environment["FUNKIS_LANG"] = "en";
    psi.Environment["FUNKIS_BACKUPDIR"] = Path.Combine(work, "backup");
    var sw = Stopwatch.StartNew();
    using var p = Process.Start(psi)!;
    var lines = new ConcurrentQueue<string>();
    var err = new StringBuilder();
    p.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
    p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
    p.BeginOutputReadLine(); p.BeginErrorReadLine();
    bool exited = p.WaitForExit(timeoutSec * 1000);
    if (!exited) { try { p.Kill(true); } catch (Exception) { } p.WaitForExit(5000); }
    else p.WaitForExit(); // flush the output
    var ms = sw.ElapsedMilliseconds;
    var step = lines.LastOrDefault(l => l.StartsWith("step "))?[5..] ?? "start";
    var detail = lines.LastOrDefault(l => l.StartsWith("detail "))?[7..] ?? "";
    if (!exited) return new(file, Kind.Hang, step, ms, $"no answer after {timeoutSec} s");
    var kind = p.ExitCode switch { 0 => Kind.Ok, 2 => Kind.Refused, 3 => Kind.Wrong, 4 => Kind.Error, 5 => Kind.NoSave, _ => Kind.Crash };
    if (kind == Kind.Crash) detail = $"exit code 0x{p.ExitCode:X8} " + err.ToString().Split('\n').FirstOrDefault()?.Trim();
    if (kind == Kind.Ok && ms > 15000) kind = Kind.Slow;
    return new(file, kind, step, ms, detail);
}

// ---- one file, in a child process ----
static int One(string original, string work)
{
    FunkisPdf.L.Init();
    void Step(string s) { Console.WriteLine("step " + s); Console.Out.Flush(); }
    void Detail(string s) { Console.WriteLine("detail " + s.ReplaceLineEndings(" ")); Console.Out.Flush(); }
    try
    {
        Step("copy");
        Directory.CreateDirectory(work);
        var path = Path.Combine(work, "test.pdf");
        File.Copy(original, path, true);
        var bytes = File.ReadAllBytes(path);

        Step("open");
        DocumentSession s;
        try { s = DocumentSession.Open(path); }
        catch (PdfException ex) { Detail(ex.Message); return 2; }

        using (s)
        {
            var n = s.PageCount;
            var pages = Enumerable.Range(0, Math.Min(n, 5)).Append(n - 1).Where(i => i >= 0).Distinct().ToList();
            foreach (var i in pages)
            {
                var sz = s.Doc.PageSizes[i];
                Step($"render page {i + 1}");
                var sc = 1000 / Math.Max(1, Math.Max(sz.Width, sz.Height));
                s.Doc.Render(i, sc, 0, 0, Math.Max(1, (int)(sz.Width * sc)), Math.Max(1, (int)(sz.Height * sc)));
                Step($"render detail page {i + 1}");
                s.Doc.Render(i, 8, sz.Width * 8 / 2 - 256, sz.Height * 8 / 2 - 256, 512, 512);
                Step($"text page {i + 1}");
                var (text, xs, ys) = s.Doc.GetPageText(i);
                s.Doc.GetTextBoxes(i);
                Step($"scale guess page {i + 1}");
                ScaleGuesser.Guess(text, xs, ys, sz.Width, sz.Height);
                Step($"line segments page {i + 1}");
                var segs = s.Doc.GetLineSegments(i);
                Step($"snapping page {i + 1}");
                var idx = new SnapIndex(segs);
                idx.Find(new Avalonia.Point(sz.Width / 2, sz.Height / 2), 6, null);
                if (idx.SegmentCount > 0) idx.Find(new Avalonia.Point(segs[0] + 1, segs[1] - 1), 6, new Avalonia.Point(0, 0));
            }

            Step("search");
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                new TextSearch(s.Doc).Find("e", s.Order, cts.Token);

            // Edit on the copy (reverse the pages, or rotate a single page), then undo -> the same bytes.
            Step("edit");
            var r = n >= 2 ? s.SetOrder(Enumerable.Range(0, n).Reverse().ToList()) : s.RotatePages([0], 1);
            if (r != CommitResult.Ok) { Detail($"edit not saved: {r} {s.LastError}"); return r == CommitResult.Failed ? 5 : 3; }
            Step("reopen edited");
            using (var re = DocumentSession.Open(path))
                if (re.PageCount != n) { Detail($"edited file has {re.PageCount} pages, expected {n}"); return 3; }
            Step("undo");
            r = s.Undo();
            if (r != CommitResult.Ok) { Detail($"undo not saved: {r} {s.LastError}"); return 3; }
            if (!File.ReadAllBytes(path).SequenceEqual(bytes)) { Detail("after undo the file is not identical to the original"); return 3; }
            Detail($"{n} pages");
        }
        Step("done");
        return 0;
    }
    catch (Exception ex)
    {
        Detail($"{ex.GetType().Name}: {ex.Message} @ {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("FunkisPdf"))?.Trim()}");
        return 4;
    }
}

enum Kind { Crash, Hang, Error, Wrong, Known, Slow, NoSave, Refused, Ok }

record Result(string File, Kind Kind, string Step, long Ms, string Detail);
