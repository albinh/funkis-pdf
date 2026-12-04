using System.Diagnostics;
using FunkisPdf.Model;
using FunkisPdf.Pdf;
using FunkisPdf.Tests;

// Checks the core without a UI: reading, rendering, scale guessing, snapping, text search,
// direct saving and file locking.
// Usage: CoreCheck                  – generates test PDFs in a temp folder and checks exact expectations
//        CoreCheck <pdf> [<pdf>…]   – general checks on your own files (copies only – the test writes to them)
// Exit code 0 = all checks passed.

bool fixtures = args.Length == 0;
string[] files;
if (fixtures)
{
    var dir = Path.Combine(Path.GetTempPath(), "funkis-corecheck-" + Environment.ProcessId);
    var (plan, other) = TestPdf.Write(dir);
    files = [plan, other];
}
else files = args;

foreach (var path in files)
{
    bool isPlan = fixtures && Path.GetFileName(path) == "plan.pdf";
    Check.Section($"{Path.GetFileName(path)} ({new FileInfo(path).Length / 1024} kB)");
    var original = File.ReadAllBytes(path);
    var sw = Stopwatch.StartNew();
    using (var s = DocumentSession.Open(path))
    {
        Console.WriteLine($"  opened in {sw.ElapsedMilliseconds} ms, {s.PageCount} pages");
        if (isPlan) Check.Equal(TestPdf.PlanPages, s.PageCount, "page count");
        Check.That(NotLocked(path), "file not locked after opening");

        for (int i = 0; i < Math.Min(s.PageCount, 4); i++)
        {
            var sz = s.Doc.PageSizes[i];
            var sc = 1400 / Math.Max(sz.Width, sz.Height);
            var px = s.Doc.Render(i, sc, 0, 0, (int)(sz.Width * sc), (int)(sz.Height * sc));
            int nonWhite = 0; for (int k = 0; k < px!.Length; k += 4) if (px[k] != 255) nonWhite++;
            Check.That(nonWhite > 0, $"page {i + 1}: renders something");

            var (text, xs, ys) = s.Doc.GetPageText(i);
            var guess = ScaleGuesser.Guess(text, xs, ys, sz.Width, sz.Height);
            var top = guess.Count > 0 ? guess[0].N : (int?)null;
            Console.WriteLine($"  page {i + 1}: scale guess " + (guess.Count == 0 ? "(none)" : string.Join(" | ", guess.Take(3).Select(x => $"1:{x.N} [{x.Reason}]"))));
            if (isPlan) Check.Equal(TestPdf.PlanScales[i], top, $"page {i + 1}: scale guess");

            // Snapping: a point just beside an endpoint should snap to it (or to another endpoint/intersection as close).
            var segs = s.Doc.GetLineSegments(i);
            var idx = new SnapIndex(segs);
            // Only segments longer than 10 pt: the ends of short curve pieces are joints, not endpoints.
            var longSegs = Enumerable.Range(0, idx.SegmentCount)
                .Where(k => Math.Abs(segs[k * 4] - segs[k * 4 + 2]) + Math.Abs(segs[k * 4 + 1] - segs[k * 4 + 3]) > 10).ToArray();
            var rnd = new Random(1); int ok = 0, tries = 0;
            for (int k = 0; k < Math.Min(200, longSegs.Length); k++)
            {
                int si = longSegs[rnd.Next(longSegs.Length)];
                var target = new Avalonia.Point(segs[si * 4], segs[si * 4 + 1]);
                var probe = target + new Avalonia.Vector(1.5, -1.0);
                var snap = idx.Find(probe, 6, null);
                tries++;
                if (snap.Kind is SnapKind.Endpoint or SnapKind.Intersection && Measurement.Dist(snap.Point, probe) <= Measurement.Dist(target, probe) + 1e-6) ok++;
            }
            if (tries > 0) Check.That(ok >= tries * 0.95, $"page {i + 1}: snaps to endpoints ({ok}/{tries})");
            if (isPlan && i < 3) Check.That(idx.SegmentCount >= 10, $"page {i + 1}: line segments read ({idx.SegmentCount})");
        }

        if (isPlan)
        {
            var size3 = s.Doc.PageSizes[2];
            Check.That(size3.Height > size3.Width, "page 3 (/Rotate 90) is shown as portrait");
            var hits = new TextSearch(s.Doc).Find(TestPdf.SearchWord, s.Order, CancellationToken.None);
            Check.Equal(TestPdf.SearchHits, hits.Count, $"search \"{TestPdf.SearchWord}\": hits");
            Check.That(hits.Select(h => h.Page).Distinct().SequenceEqual(TestPdf.SearchPages), "search: hits on pages 1–3, in order",
                string.Join(",", hits.Select(h => h.Page)));
            Check.That(hits.All(h => new Avalonia.Rect(s.Doc.PageSizes[h.Page]).Contains(h.Bounds)), "search: hit boxes inside their page (rotated page too)");
        }

        if (s.PageCount >= 2)
        {
            // Direct save: reverse the pages and drop the last one.
            var order = s.Order.ToList(); order.Reverse(); order.RemoveAt(order.Count - 1);
            sw.Restart();
            var r = s.SetOrder(order);
            Console.WriteLine($"  edit saved in {sw.ElapsedMilliseconds} ms");
            Check.Equal(CommitResult.Ok, r, "edit: saved");
            Check.That(s.BackupPath != null && File.ReadAllBytes(s.BackupPath).SequenceEqual(original), "edit: backup of the original");
            using (var re = DocumentSession.Open(path))
            {
                Check.Equal(order.Count, re.PageCount, "edit: page count on disk");
                Check.That(re.Doc.PageSizes[0] == s.Doc.PageSizes[order[0]], "edit: first page on disk is the right one");
            }
            Check.That(NotLocked(path), "file not locked after the edit");
            if (Marks(original).Outlines) Check.That(Marks(File.ReadAllBytes(path)).Outlines, "edit: bookmarks kept");

            // Another program has the file open for writing -> nothing changes.
            var disk = File.ReadAllBytes(path);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                var before = s.Order.ToList();
                r = s.RotatePages([s.Order[0]], 1);
                Check.Equal(CommitResult.CouldNotLock, r, "locked by another program: refused");
                Check.That(s.Order.SequenceEqual(before) && s.Rotation.All(x => x == 0), "locked: view unchanged");
            }
            Check.That(File.ReadAllBytes(path).SequenceEqual(disk), "locked: file untouched");

            // Undo -> exactly the original.
            r = s.Undo();
            Check.Equal(CommitResult.Ok, r, "undo: saved");
            Check.That(File.ReadAllBytes(path).SequenceEqual(original), "undo: file identical to the original");

            // Changed from outside -> we don't overwrite.
            File.WriteAllBytes(path, [.. original, (byte)10]);
            r = s.Redo();
            Check.Equal(CommitResult.ChangedOnDisk, r, "changed on disk: refused");
            Check.Equal(original.Length + 1, File.ReadAllBytes(path).Length, "changed on disk: file untouched");
            File.WriteAllBytes(path, original);
        }
    }

    // Rotation is saved and restored (fresh session).
    using (var s = DocumentSession.Open(path))
    {
        var before = s.Doc.PageSizes[0];
        Check.Equal(CommitResult.Ok, s.RotatePages([0], 1), "rotate: saved");
        using (var re = DocumentSession.Open(path))
            Check.That(Math.Abs(re.Doc.PageSizes[0].Width - before.Height) < 0.5 && Math.Abs(re.Doc.PageSizes[0].Height - before.Width) < 0.5,
                "rotate: page turned on disk", $"{before} -> {re.Doc.PageSizes[0]}");
        Check.Equal(CommitResult.Ok, s.RestoreOriginal(), "restore original: saved");
        Check.That(File.ReadAllBytes(path).SequenceEqual(original), "restore original: file identical");
    }
}

if (fixtures)
{
    Check.Section("safe saving and backups");
    var root = Path.Combine(Path.GetTempPath(), "funkis-safe-" + Environment.ProcessId);
    if (Directory.Exists(root)) Directory.Delete(root, true);
    var plan = TestPdf.PlanBytes();
    var a = Path.Combine(root, "a", "plan.pdf");
    var b = Path.Combine(root, "b", "plan.pdf");
    foreach (var f in new[] { a, b }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllBytes(f, plan); }
    var created = File.GetCreationTimeUtc(a);

    // Same file name in two folders, edited within the same second: two backups, neither overwritten.
    using (var sa = DocumentSession.Open(a))
    using (var sb = DocumentSession.Open(b))
    {
        Check.Equal(CommitResult.Ok, sa.RotatePages([0], 1), "edit a: saved");
        Check.Equal(CommitResult.Ok, sb.RotatePages([1], 1), "edit b: saved");
        Check.That(sa.BackupPath != null && sb.BackupPath != null && sa.BackupPath != sb.BackupPath, "same name, two folders: two backup files",
            $"{sa.BackupPath} | {sb.BackupPath}");
        Check.That(File.ReadAllBytes(sa.BackupPath!).SequenceEqual(plan) && File.ReadAllBytes(sb.BackupPath!).SequenceEqual(plan), "both backups hold the original");
        Check.That(Directory.GetFiles(Path.GetDirectoryName(a)!).Length == 1, "no temporary file left next to the PDF");
        Check.Equal(created, File.GetCreationTimeUtc(a), "the replaced file keeps its creation time");
        Check.That(NotLocked(a), "not locked after the edit");
    }

    // The backup can't be made -> the file is not changed.
    File.WriteAllBytes(b, plan);
    var blocker = Path.Combine(root, "not-a-folder");
    File.WriteAllText(blocker, "x");
    var oldEnv = Environment.GetEnvironmentVariable("FUNKIS_BACKUPDIR");
    Environment.SetEnvironmentVariable("FUNKIS_BACKUPDIR", Path.Combine(blocker, "backup"));
    using (var s = DocumentSession.Open(b))
    {
        Check.Equal(CommitResult.Failed, s.RotatePages([0], 1), "no backup possible: edit refused");
        Check.That(s.Rotation.All(x => x == 0), "no backup possible: view unchanged");
        Check.That(File.ReadAllBytes(b).SequenceEqual(plan), "no backup possible: file untouched");
    }
    Environment.SetEnvironmentVariable("FUNKIS_BACKUPDIR", oldEnv);

    Check.Section("measurements follow the page, not the page number");
    static Measurement Len(int page) { var m = new Measurement(MeasureKind.Length, page); m.Points.Add(new(100, 100)); m.Points.Add(new(200, 100)); return m; }
    byte[] Reordered(params int[] order) { using var d = PdfDoc.Load(plan); return d.SaveEdited(order, new int[TestPdf.PlanPages]); }

    // Another program moves page 2 after page 3 (same page count) and then drops the last page.
    using (var old = DocumentSession.FromBytes(b, plan))
    {
        old.Measurements.Add(Len(1)); old.Measurements.Add(Len(2)); old.Measurements.Add(Len(3));
        old.Scales[1] = 1.0; old.Scales[3] = 2.0;
        using var fresh = DocumentSession.FromBytes(b, Reordered(0, 2, 1, 3));
        fresh.PrepareInherit(old);
        int dropped = fresh.InheritFrom(old);
        Check.Equal(0, dropped, "pages swapped: nothing dropped");
        Check.That(fresh.Measurements.Select(m => m.Page).SequenceEqual([2, 1, 3]), "pages swapped: measurements moved with their pages",
            string.Join(",", fresh.Measurements.Select(m => m.Page)));
        Check.That(fresh.Scales.TryGetValue(2, out var sc) && sc == 1.0 && fresh.Scales[3] == 2.0 && !fresh.Scales.ContainsKey(1), "pages swapped: scales moved with their pages");
    }
    using (var old = DocumentSession.FromBytes(b, plan))
    {
        old.Measurements.Add(Len(0)); old.Measurements.Add(Len(3));
        using var fresh = DocumentSession.FromBytes(b, Reordered(0, 1, 2));
        fresh.PrepareInherit(old);
        Check.Equal(1, fresh.InheritFrom(old), "page removed: its measurement dropped");
        Check.That(fresh.Measurements.Count == 1 && fresh.Measurements[0].Page == 0, "page removed: the others kept");
    }
    // A different drawing with the same page count: nothing carried over.
    using (var old = DocumentSession.FromBytes(b, plan))
    {
        old.Measurements.Add(Len(0));
        using var fresh = DocumentSession.FromBytes(b, TestPdf.OtherBytes());
        fresh.PrepareInherit(old);
        Check.Equal(1, fresh.InheritFrom(old), "other content: measurement dropped");
        Check.Equal(0, fresh.Measurements.Count, "other content: nothing shown on the wrong drawing");
    }
    // After our own edits (moved + rotated pages), saving: everything follows.
    using (var old = DocumentSession.Open(b))
    {
        old.Measurements.Add(Len(0)); old.Measurements.Add(Len(2));
        Check.Equal(CommitResult.Ok, old.SetOrder([2, 0, 1, 3]), "own move: saved");
        Check.Equal(CommitResult.Ok, old.RotatePages([0], 1), "own rotate: saved");
        using var fresh = DocumentSession.Open(b);
        fresh.PrepareInherit(old);
        Check.Equal(0, fresh.InheritFrom(old, old.Order), "own edits: nothing dropped");
        Check.That(fresh.Measurements.Select(m => m.Page).SequenceEqual([1, 0]), "own edits: measurements on the right pages",
            string.Join(",", fresh.Measurements.Select(m => m.Page)));
    }
    Directory.Delete(root, true);

    // Printing, through "Microsoft Print to PDF" to a file (skipped where that printer doesn't exist).
    Check.Section("printing");
    Check.Equal(Environment.Is64BitProcess ? 136 : 84, Printing.DialogStructSize, "print dialog: PRINTDLGEX has the Windows layout");
    const string printer = "Microsoft Print to PDF";
    using var job = OperatingSystem.IsWindows() ? Printing.ForPrinter(printer, Enumerable.Range(0, TestPdf.PlanPages)) : null;
    if (job == null) Console.WriteLine($"  (skipped: no \"{printer}\")");
    else
    {
        var outFile = Path.Combine(Path.GetTempPath(), $"funkis-print-{Environment.ProcessId}.pdf");
        File.Delete(outFile);
        using var doc = PdfDoc.Load(plan);
        var sw = Stopwatch.StartNew();
        var pr = Printing.Print(job, doc, "plan.pdf", PrintScaling.ActualSize, outFile);
        Check.Equal(TestPdf.PlanPages, pr.Pages, "print: all pages sent");
        Check.That(pr.MinScale == 1 && pr.MaxScale == 1, "print: actual size is 100 %");
        Console.WriteLine($"  printed in {sw.ElapsedMilliseconds} ms");
        // The spooler writes the file after the job is handed over.
        PdfDoc? printed = null;
        for (int i = 0; i < 120 && printed == null; i++)
        {
            try { printed = PdfDoc.Load(DocumentSession.ReadShared(outFile)); }
            catch (Exception ex) when (ex is IOException or PdfException) { Thread.Sleep(250); }
        }
        Check.That(printed != null, "print: output file written");
        if (printed != null)
            using (printed)
            {
                Check.Equal(TestPdf.PlanPages, printed.PageCount, "print: page count");
                for (int i = 0; i < printed.PageCount; i++)
                {
                    var src = doc.PageSizes[i]; var dst = printed.PageSizes[i];
                    Check.That(src.Width > src.Height == dst.Width > dst.Height, $"print: page {i + 1} on paper turned the same way",
                        $"{src.Width:0}x{src.Height:0} -> {dst.Width:0}x{dst.Height:0}");
                    var px = printed.Render(i, 0.5, 0, 0, (int)(dst.Width * 0.5), (int)(dst.Height * 0.5))!;
                    int ink = 0; for (int k = 0; k < px.Length; k += 4) if (px[k] < 128) ink++;
                    Check.That(ink > 50, $"print: page {i + 1} has the drawing on it ({ink} dark pixels)");
                    // Fits on the paper -> printed at 100 %: what is drawn sits at the same place, in the same size.
                    if (Math.Abs(src.Width - dst.Width) < 3 && Math.Abs(src.Height - dst.Height) < 3)
                    {
                        var ia = InkBox(doc, i); var ip = InkBox(printed, i);
                        Check.That(Math.Abs(ia.X - ip.X) < 2.5 && Math.Abs(ia.Y - ip.Y) < 2.5 && Math.Abs(ia.Width - ip.Width) < 2.5 && Math.Abs(ia.Height - ip.Height) < 2.5,
                            $"print: page {i + 1} printed to scale", $"{ia} -> {ip}");
                    }
                }
            }
        File.Delete(outFile);

        // Shrink large pages: A3 shrunk onto the default paper (A4 or Letter), the whole frame on the sheet.
        using var job2 = Printing.ForPrinter(printer, [0])!;
        var paper = Printing.PaperSizeMm(job2);
        Console.WriteLine($"  default paper: {Printing.PaperName(paper.Long, paper.Short)}");
        Check.That(!Printing.Fits(doc.PageSizes[0], paper) && Printing.Fits(doc.PageSizes[3], paper), "print: A3 page doesn't fit the default paper, A4 page does");
        Check.Equal("A1 (841 × 594 mm)", Printing.PaperName(841, 594), "paper name: A1");
        Check.Equal("500 × 700 mm", Printing.PaperName(500, 700), "paper name: other size");
        var pr2 = Printing.Print(job2, doc, "plan.pdf", PrintScaling.ShrinkLarge, outFile);
        Check.That(pr2.Pages == 1 && pr2.MinScale is > 0.5 and < 0.9, $"print, shrink large pages: A3 shrunk ({pr2.MinScale:0.00})");
        PdfDoc? fitted = null;
        for (int i = 0; i < 120 && fitted == null; i++)
        {
            try { fitted = PdfDoc.Load(DocumentSession.ReadShared(outFile)); }
            catch (Exception ex) when (ex is IOException or PdfException) { Thread.Sleep(250); }
        }
        Check.That(fitted != null, "print, shrink large pages: output file written");
        if (fitted != null)
            using (fitted)
            {
                var box = InkBox(fitted, 0); var sheet = fitted.PageSizes[0];
                // The frame is 20 pt in on the A3 page: all four sides must be on the sheet, none cut.
                Check.That(box.X > 5 && box.Y > 5 && box.Right < sheet.Width - 5 && box.Bottom < sheet.Height - 5 && box.Width > sheet.Width * 0.8,
                    "print, shrink large pages: the whole page is on the sheet", $"{box} on {sheet}");
            }
        File.Delete(outFile);

        // Shrink large pages leaves a page that fits at 100 %.
        using var job3 = Printing.ForPrinter(printer, [3])!;
        var pr3 = Printing.Print(job3, doc, "plan.pdf", PrintScaling.ShrinkLarge, outFile);
        Check.That(pr3.MinScale == 1, "print, shrink large pages: an A4 page stays at 100 %");
        for (int i = 0; i < 120 && !File.Exists(outFile); i++) Thread.Sleep(250);
        Thread.Sleep(500);
        try { File.Delete(outFile); } catch (IOException) { }
    }
}

// Crash log: breadcrumbs, reports, and noticing a session that ended without shutting down.
{
    Check.Section("crash log");
    var logs = Path.Combine(Path.GetTempPath(), "funkis-crashlog-" + Environment.ProcessId);
    if (Directory.Exists(logs)) Directory.Delete(logs, true);

    FunkisPdf.Crash.Start(logs);
    Check.That(FunkisPdf.Crash.PreviousCrash == null, "first start: no previous crash");
    Check.Equal(Environment.ProcessId.ToString(), File.ReadAllText(Path.Combine(logs, "running")), "marker holds our process id");
    FunkisPdf.Crash.Note("open drawing.pdf");
    FunkisPdf.Crash.Stop();
    Check.That(!File.Exists(Path.Combine(logs, "running")), "normal stop removes the marker");

    FunkisPdf.Crash.Start(logs);
    Check.That(FunkisPdf.Crash.PreviousCrash == null, "after a normal stop: no previous crash");

    // A report for an error the program survives.
    string? reported = null;
    void OnReported(Exception _, string p) => reported = p;
    FunkisPdf.Crash.Reported += OnReported;
    FunkisPdf.Crash.Note("rotate page 3");
    var report = FunkisPdf.Crash.Report(new InvalidOperationException("test error"), "test");
    Check.That(report != null && File.Exists(report), "report written");
    var text = report != null ? File.ReadAllText(report) : "";
    Check.That(text.Contains("test error") && text.Contains("InvalidOperationException"), "report has the error");
    Check.That(text.Contains("rotate page 3"), "report has the last actions");
    Check.That(text.Contains("Windows:") && text.Contains(FunkisPdf.Crash.Version), "report has version and system");
    Check.Equal(report, reported, "the UI is told about it");

    // A failing task started without waiting for it is reported instead of vanishing.
    reported = null;
    FunkisPdf.Crash.Fire(Task.Run(() => throw new FormatException("background failure")));
    for (int i = 0; i < 100 && reported == null; i++) Thread.Sleep(20);
    Check.That(reported != null && File.ReadAllText(reported).Contains("background failure"), "failing background task reported");
    FunkisPdf.Crash.Reported -= OnReported;

    // A session that ended without Stop() (a crash .NET couldn't catch): the marker points to a dead process.
    var dead = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
    dead.WaitForExit();
    FunkisPdf.Crash.Note("render page 7 of big.pdf");
    File.WriteAllText(Path.Combine(logs, "running"), dead.Id.ToString());
    FunkisPdf.Crash.Start(logs);
    var prev = FunkisPdf.Crash.PreviousCrash;
    Check.That(prev != null && File.Exists(prev), "next start notices the crash");
    Check.That(prev != null && File.ReadAllText(prev).Contains("render page 7 of big.pdf"), "its report has the last actions");
    FunkisPdf.Crash.Stop();
}

return Check.Finish();

/// <summary>The box around everything dark on a page, in points.</summary>
static Avalonia.Rect InkBox(PdfDoc d, int page)
{
    int w = (int)d.PageSizes[page].Width, h = (int)d.PageSizes[page].Height;
    var px = d.Render(page, 1, 0, 0, w, h)!;
    int x0 = w, y0 = h, x1 = -1, y1 = -1;
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (px[(y * w + x) * 4] < 128) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
    return x1 < 0 ? default : new Avalonia.Rect(x0, y0, x1 - x0, y1 - y0);
}

static bool NotLocked(string path)
{
    try { using var w = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
    catch (IOException) { return false; }
}

static (bool Outlines, bool AcroForm) Marks(byte[] b)
{
    var t = System.Text.Encoding.Latin1.GetString(b);
    return (t.Contains("/Outlines"), t.Contains("/AcroForm"));
}
