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
