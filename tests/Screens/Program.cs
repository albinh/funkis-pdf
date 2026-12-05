using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FunkisPdf;
using FunkisPdf.Model;
using FunkisPdf.Tests;
using FunkisPdf.UI;

// Runs the real window without a screen, simulates mouse and keyboard, checks the results and saves screenshots.
// Usage: Screens [<out-folder>]   (default: artifacts/screens-<language>)
// Uses generated test PDFs (see TestPdf). Set FUNKIS_LANG=sv or en to choose the language.
// Exit code 0 = all checks passed.

L.Init();
var lang = L.IsSwedish ? "sv" : "en";
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("artifacts", "screens-" + lang));
var work = Path.Combine(outDir, "files");
if (Directory.Exists(work)) Directory.Delete(work, true);
var (planPath, otherPath) = TestPdf.Write(work);
var pdf = Path.Combine(work, "doc.pdf");
var other = Path.Combine(work, "b.pdf");
File.Move(planPath, pdf);
File.Move(otherPath, other);
var planBytes = File.ReadAllBytes(pdf);
var otherBytes = File.ReadAllBytes(other);
Console.WriteLine($"Language: {lang}, output: {outDir}");

// Crash log in the output folder, made to look as if the previous session crashed (a marker for a dead process).
var logs = Path.Combine(outDir, "logs");
if (Directory.Exists(logs)) Directory.Delete(logs, true);
Directory.CreateDirectory(logs);
File.WriteAllText(Path.Combine(logs, "session.log"), "12:00:00.000 opened earlier.pdf: 3 pages\n");
var dead = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
dead.WaitForExit();
File.WriteAllText(Path.Combine(logs, "running"), dead.Id.ToString());
Crash.Start(logs);

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();
MainWindow.InstallErrorHandling();

string Sv(string sv, string en) => L.IsSwedish ? sv : en;

void Pump(int ms)
{
    var end = DateTime.Now.AddMilliseconds(ms);
    while (DateTime.Now < end)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Thread.Sleep(15);
    }
}
// Pumps until the condition holds (or the timeout passes). Keeps the test fast locally and patient on slow CI machines.
bool WaitFor(Func<bool> cond, int timeoutMs = 5000)
{
    var end = DateTime.Now.AddMilliseconds(timeoutMs);
    while (DateTime.Now < end)
    {
        if (cond()) { Pump(50); return true; }
        Pump(30);
    }
    return cond();
}
void Shot(TopLevel t, string name) { Pump(150); t.CaptureRenderedFrame()?.Save(Path.Combine(outDir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
void Click(TopLevel t, Point p, MouseButton b = MouseButton.Left)
{
    t.MouseMove(p, RawInputModifiers.None); Pump(30);
    t.MouseDown(p, b, RawInputModifiers.None); Pump(30);
    t.MouseUp(p, b, RawInputModifiers.None); Pump(60);
}
void Key1(TopLevel t, Key k, PhysicalKey pk, string? sym, RawInputModifiers mods = RawInputModifiers.None)
{
    t.KeyPress(k, mods, pk, sym); Pump(40); if (t is Window win && !win.IsVisible) return; try { t.KeyRelease(k, mods, pk, sym); } catch (ObjectDisposedException) { } Pump(80);
}
T Field<T>(object o, string name) => (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(o)!;
DocumentSession? Session(MainWindow win) => (DocumentSession?)typeof(MainWindow).GetField("_s", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(win);
string Toast(MainWindow win) => Field<TextBlock>(win, "_toastText").Text + "  " + Field<TextBlock>(win, "_toastAction").Text;
Task Invoke(MainWindow win, string method, params object[] a) =>
    (Task?)typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(win, a) ?? Task.CompletedTask;
var windows = (System.Collections.IList)typeof(MainWindow).GetField("Windows", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

void Step(string name, Action body)
{
    Check.Section(name);
    try { body(); }
    catch (Exception ex) { Check.That(false, "no exception", ex.ToString()); }
}

MainWindow w = null!;

Step("1. Empty window", () =>
{
    var empty = new MainWindow(null) { Width = 1400, Height = 880 };
    empty.Show(); Pump(400); Shot(empty, "01-empty");
    Check.Equal("Funkis PDF", empty.Title, "title");
    Check.Equal(Sv("Funkis PDF stängdes oväntat förra gången.  Visa logg", "Funkis PDF closed unexpectedly last time.  Show log"),
        Field<TextBlock>(empty, "_toastText").Text + "  " + Field<TextBlock>(empty, "_toastAction").Text, "toast about the previous crash");
    empty.Close(); Pump(100);
});

Step("2. Open a file", () =>
{
    w = new MainWindow(pdf) { Width = 1400, Height = 880 };
    w.Show();
    Check.That(WaitFor(() => Session(w) != null), "file loaded");
    Pump(1500);
    Shot(w, "02-opened");
    Check.Equal(TestPdf.PlanPages, Session(w)!.PageCount, "page count");
    Check.Equal("doc.pdf – Funkis PDF", w.Title, "title");
});

Step("2a. Resizing the window zooms the drawing with it", () =>
{
    var canvas = Field<PdfCanvas>(w, "_canvas");
    // A fitted page stays fitted.
    canvas.FitPage(0); Pump(200);
    double z0 = canvas.Zoom;
    w.Width = 1000; w.Height = 640; Pump(400);
    double z1 = canvas.Zoom;
    Check.That(z1 < z0 * 0.8, "smaller window: zoomed out", $"{z0:0.000} -> {z1:0.000}");
    Shot(w, "02a-smaller-window");
    w.Width = 1400; w.Height = 880; Pump(400);
    Check.That(Math.Abs(canvas.Zoom - z0) / z0 < 0.02, "back to the old size: same zoom again", $"{z0:0.000} -> {canvas.Zoom:0.000}");
    // Zoomed in on a detail: zooms in proportion and back again.
    canvas.SetZoom(2.0); Pump(200);
    double zd = canvas.Zoom;
    w.Width = 1000; w.Height = 640; Pump(400);
    Check.That(canvas.Zoom < zd * 0.8, "zoomed in, smaller window: zoomed out with it", $"{zd:0.000} -> {canvas.Zoom:0.000}");
    w.Width = 1400; w.Height = 880; Pump(400);
    Check.That(Math.Abs(canvas.Zoom - zd) / zd < 0.01, "zoomed in, back to the old size: same zoom", $"{zd:0.000} -> {canvas.Zoom:0.000}");
    double z2 = canvas.Zoom;
    Key1(w, Key.B, PhysicalKey.B, "b", RawInputModifiers.Control); Pump(300);
    Check.Equal(z2, canvas.Zoom, "hiding the page panel doesn't zoom");
    Key1(w, Key.B, PhysicalKey.B, "b", RawInputModifiers.Control); Pump(300);
    Check.Equal(z2, canvas.Zoom, "showing it again doesn't zoom either");
    canvas.FitPage(0); Pump(200);
});

Step("2b. Snapping while measuring (zoomed in on page 2)", () =>
{
    var canvas = Field<PdfCanvas>(w, "_canvas");
    var sess = Session(w)!;
    canvas.ScrollToPage(1); Pump(200);
    canvas.SetZoom(1.6); Pump(200);
    // Centre the view on the floor plan (page 2 plan spans x 300–780, y 262–582 in page coordinates).
    canvas.RevealHit(new SearchHit(1, [new Rect(500, 400, 80, 40)])); Pump(300);
    sess.Scales[1] = 100 * FunkisPdf.Pdf.ScaleGuesser.MmPerPoint;
    Key1(w, Key.L, PhysicalKey.L, "l");
    var segs = sess.Doc.GetLineSegments(1);
    var p2s = typeof(PdfCanvas).GetMethod("PageToScreen", BindingFlags.NonPublic | BindingFlags.Instance)!;
    var origin = (Vector)canvas.TranslatePoint(new Point(0, 0), w)!.Value;
    Point Scr(double x, double y) => (Point)p2s.Invoke(canvas, [1, new Point(x, y)])! + origin;
    var view = new Rect(canvas.TranslatePoint(new Point(0, 0), w)!.Value, canvas.Bounds.Size).Deflate(40);
    // Ends of long lines that are on screen: the two that are furthest apart.
    var pts = Enumerable.Range(0, segs.Length / 4)
        .Where(k => Math.Abs(segs[k * 4] - segs[k * 4 + 2]) + Math.Abs(segs[k * 4 + 1] - segs[k * 4 + 3]) > 20)
        .Select(k => (P: new Point(segs[k * 4], segs[k * 4 + 1]), S: Scr(segs[k * 4], segs[k * 4 + 1])))
        .Where(t => view.Contains(t.S)).ToList();
    Check.That(pts.Count >= 2, "line ends visible on screen", pts.Count.ToString());
    if (pts.Count < 2) return;
    var (a, b) = pts.SelectMany(x => pts.Select(y => (x, y))).MaxBy(t => Measurement.Dist(t.x.S, t.y.S));
    w.MouseMove(a.S + new Vector(5, 4), RawInputModifiers.None); Pump(300);
    Shot(w, "03-snap-marker");
    Click(w, a.S + new Vector(5, 4));
    Click(w, b.S + new Vector(-4, 5));
    Key1(w, Key.Enter, PhysicalKey.Enter, null);
    var m = sess.Measurements.LastOrDefault();
    Check.That(m != null && m.Points.Count == 2, "measurement made");
    if (m != null && m.Points.Count == 2)
    {
        Check.That(Measurement.Dist(m.Points[0], a.P) < 0.01, "start snapped to the line end", $"{m.Points[0]} vs {a.P}");
        Check.That(Measurement.Dist(m.Points[1], b.P) < 0.01, "end snapped to the line end", $"{m.Points[1]} vs {b.P}");
    }
    Shot(w, "04-snapped-measurement");
    sess.Measurements.Clear(); sess.Scales.Clear();
    Key1(w, Key.Escape, PhysicalKey.Escape, null);
    canvas.FitPage(0); Pump(300);
});

var c = new Point(156 + (1400 - 156) / 2.0, 47 + (880 - 47 - 29) / 2.0);

Step("3. Scale question and measuring", () =>
{
    Key1(w, Key.L, PhysicalKey.L, "l");
    Click(w, c + new Vector(-260, -120));
    var dlg = WaitFor(() => w.OwnedWindows.Count > 0, 3000) ? w.OwnedWindows[0] : null;
    Check.That(dlg != null, "scale dialog opens on the first measurement");
    if (dlg == null) return;
    Shot(dlg, "05-scale-dialog");
    var box = dlg.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
    Check.Equal("200", box?.Text, "dialog suggests 1:200 (1:100 at A1, printed at A3)");
    Check.Equal(Sv("Skala", "Scale"), dlg.Title, "dialog title");
    Key1(dlg, Key.Enter, PhysicalKey.Enter, null);
    Check.That(WaitFor(() => w.OwnedWindows.Count == 0, 2000), "dialog closed with Enter");
    var s = Session(w)!;
    Check.That(s.Scales.TryGetValue(0, out var k) && Fmt.Scale(k) == "1:200", "page 1 now has scale 1:200");

    // Length: the first click after the dialog starts the measurement; clicking the last point finishes.
    Click(w, c + new Vector(-260, -120));
    Click(w, c + new Vector(120, -120));
    Click(w, c + new Vector(120, 60));
    w.MouseMove(c + new Vector(260, 150), RawInputModifiers.None); Pump(200);
    Shot(w, "06-measuring");
    var info = Field<PdfCanvas>(w, "_canvas").MeasurementInfo();
    Check.That(info?.StartsWith(Sv("Längd ", "Length ")) == true, "status bar shows the length while measuring", info);
    Click(w, c + new Vector(320, 200));
    w.MouseMove(c + new Vector(322, 202), RawInputModifiers.None); Pump(200);
    Click(w, c + new Vector(322, 202));
    Check.That(Field<PdfCanvas>(w, "_canvas").Draft == null, "length finished by clicking the last point");
    Check.Equal(1, s.Measurements.Count, "one measurement");

    // Area
    Key1(w, Key.A, PhysicalKey.A, "a");
    foreach (var v in new[] { new Vector(-200, 0), new Vector(40, 0), new Vector(40, 180), new Vector(-200, 180) })
        Click(w, c + v);
    Key1(w, Key.Enter, PhysicalKey.Enter, null);
    Check.Equal(2, s.Measurements.Count, "area added");
    Shot(w, "07-measurements");
    Key1(w, Key.V, PhysicalKey.V, "v");
});

Step("4. Move a page by dragging (saved directly)", () =>
{
    var thumbs = Field<ThumbnailList>(w, "_thumbs");
    var tops = Field<double[]>(thumbs, "_tops");
    var hs = Field<double[]>(thumbs, "_heights");
    var origin = thumbs.TranslatePoint(new Point(0, 0), w)!.Value;
    var from = origin + new Vector(thumbs.Bounds.Width / 2, tops[0] + hs[0] / 2);
    var to = origin + new Vector(thumbs.Bounds.Width / 2, tops[3] + 4);
    w.MouseMove(from, RawInputModifiers.None); Pump(30);
    w.MouseDown(from, MouseButton.Left, RawInputModifiers.None); Pump(30);
    for (int i = 1; i <= 10; i++) { w.MouseMove(from + (to - from) * (i / 10.0), RawInputModifiers.LeftMouseButton); Pump(30); }
    Shot(w, "08-dragging-page");
    w.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
    var s = Session(w)!;
    Check.That(WaitFor(() => s.IsDirty), "page order changed");
    Check.Equal("1,2,0,3", string.Join(",", s.Order), "page 1 now after page 3");
    Check.That(File.ReadAllBytes(pdf).SequenceEqual(s.DiskBytes), "saved to the file");
    Check.Equal(Sv("Sida 1 flyttad · sparat  Ångra", "Page 1 moved · saved  Undo"), Toast(w), "toast");
    Shot(w, "09-moved-toast");
});

Step("5. Undo", () =>
{
    var s = Session(w)!;
    Key1(w, Key.Z, PhysicalKey.Z, "z", RawInputModifiers.Control);
    Check.That(WaitFor(() => !s.IsDirty), "order restored");
    Check.That(File.ReadAllBytes(pdf).SequenceEqual(planBytes), "file identical to the original");
    Check.Equal(Sv("Ångrat · sparat  Gör om", "Undone · saved  Redo"), Toast(w), "toast");
    Shot(w, "10-undone");
});

Step("6. Dark mode", () =>
{
    Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
    Pump(500);
    Shot(w, "11-dark");
    Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
    Pump(300);
});

Step("7. File changed by another program -> reloads", () =>
{
    File.WriteAllBytes(pdf, otherBytes);
    if (!WaitFor(() => Session(w)?.PageCount == TestPdf.OtherPages, 4000))
    {
        // The watcher starts a short timer, and timers don't run without a screen: run the reload check directly.
        Console.WriteLine("  (reload timer doesn't run headless: calling the reload check directly)");
        Invoke(w, "ReloadCheck");
    }
    Check.That(WaitFor(() => Session(w)?.PageCount == TestPdf.OtherPages, 3000), "new content shown", Session(w)?.PageCount.ToString());
    Shot(w, "12-reloaded");
    File.WriteAllBytes(pdf, planBytes);
    if (!WaitFor(() => Session(w)?.PageCount == TestPdf.PlanPages, 4000)) Invoke(w, "ReloadCheck");
    Check.That(WaitFor(() => Session(w)?.PageCount == TestPdf.PlanPages, 3000), "changed back: original shown again");
});

Step("8. Browse the folder; one window per file", () =>
{
    Invoke(w, "Navigate", 1);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "b.pdf", 3000), "→ shows the next file in the folder", Session(w)?.Path);
    Shot(w, "13-browsed");
    int n0 = windows.Count;
    typeof(MainWindow).GetMethod("OpenPath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [pdf]);
    Check.That(WaitFor(() => windows.Count == n0 + 1, 3000), "another file opens in a new window");
    typeof(MainWindow).GetMethod("OpenPath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [pdf]);
    Pump(500);
    Check.Equal(n0 + 1, windows.Count, "the same file again activates its window");
    // Back to one window showing doc.pdf.
    Key1((Window)windows[windows.Count - 1]!, Key.W, PhysicalKey.W, "w", RawInputModifiers.Control);
    Check.That(WaitFor(() => windows.Count == n0, 2000), "Ctrl+W closes the window");
    Invoke(w, "Navigate", 1);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "doc.pdf", 3000), "→ wraps around to the first file");
});

Step("8a. Arrows at the edges of the drawing", () =>
{
    var prevArrow = Field<Border>(w, "_edgePrev");
    var nextArrow = Field<Border>(w, "_edgeNext");
    var canvas = Field<PdfCanvas>(w, "_canvas");
    var c = canvas.TranslatePoint(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), w)!.Value;
    w.MouseMove(c, RawInputModifiers.None); Pump(100);
    Check.That(!prevArrow.IsHitTestVisible && !nextArrow.IsHitTestVisible, "hidden with the mouse in the middle");
    var edge = canvas.TranslatePoint(new Point(canvas.Bounds.Width - 30, canvas.Bounds.Height / 2), w)!.Value;
    w.MouseMove(edge, RawInputModifiers.None); Pump(250);
    Check.That(nextArrow.IsHitTestVisible && !prevArrow.IsHitTestVisible, "right arrow shown near the right edge");
    Shot(w, "13a-edge-arrow");
    Click(w, nextArrow.TranslatePoint(new Point(22, 22), w)!.Value);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "b.pdf", 3000), "clicking it shows the next file", Session(w)?.Path);
    Invoke(w, "Navigate", -1);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "doc.pdf", 3000), "back to doc.pdf");
    w.MouseMove(c, RawInputModifiers.None); Pump(100);
});

Step("8b. Click \"Choose another PDF in the same folder\": list of the folder's PDFs with previews", () =>
{
    var name = Field<TextBlock>(w, "_folderPos");
    Click(w, name.TranslatePoint(new Point(10, 8), w)!.Value);
    var popup = Field<Avalonia.Controls.Primitives.Popup>(w, "_folderPopup");
    Check.That(WaitFor(() => popup.IsOpen, 2000), "the list opens");
    var rows = (System.Collections.IList)typeof(MainWindow).GetField("_folderRows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
    Check.Equal(2, rows.Count, "both PDFs in the folder are listed");
    Image Thumb(int i) => (Image)rows[i]!.GetType().GetField("Item3")!.GetValue(rows[i])!;
    Check.That(WaitFor(() => Thumb(0).Source != null && Thumb(1).Source != null, 8000), "previews are drawn");
    var meta = (TextBlock)rows[0]!.GetType().GetField("Item4")!.GetValue(rows[0])!;
    Check.That(meta.Text?.StartsWith(Sv("2 sidor", "2 pages")) == true || meta.Text?.StartsWith(Sv($"{TestPdf.PlanPages} sidor", $"{TestPdf.PlanPages} pages")) == true, "page count shown", meta.Text);
    var filter = Field<TextBox>(w, "_folderFilter");
    var pop = TopLevel.GetTopLevel(filter)!;
    Shot(pop, "13b-folder-list");
    filter.Text = "b."; Pump(100);
    Check.Equal(1, rows.Count, "typing filters the list");
    Key1(pop, Key.Enter, PhysicalKey.Enter, null);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "b.pdf", 3000), "Enter opens the file", Session(w)?.Path);
    Check.That(!popup.IsOpen, "and closes the list");
    Invoke(w, "Navigate", 1);
    Check.That(WaitFor(() => Path.GetFileName(Session(w)?.Path) == "doc.pdf", 3000), "back to doc.pdf");
});

Step("9. Presentation mode", () =>
{
    var canvas = Field<PdfCanvas>(w, "_canvas");
    canvas.FitPage(0); Pump(200);
    Key1(w, Key.L, PhysicalKey.L, "l", RawInputModifiers.Control);
    Check.That(WaitFor(() => w.WindowState == WindowState.FullScreen, 2000), "Ctrl+L: full screen");
    Key1(w, Key.Right, PhysicalKey.ArrowRight, null);
    Check.That(WaitFor(() => canvas.CurrentPage == 1, 2000), "→: next page", canvas.CurrentPage.ToString());
    Shot(w, "14-presentation");
    var mid = canvas.TranslatePoint(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), w)!.Value;
    w.MouseWheel(mid, new Vector(0, -1), RawInputModifiers.None); Pump(150);
    Check.Equal(2, canvas.CurrentPage, "wheel down: next whole page");
    w.MouseWheel(mid, new Vector(0, -1), RawInputModifiers.None); Pump(50);
    Check.Equal(2, canvas.CurrentPage, "a second notch right after is ignored (touchpad swipes keep scrolling)");
    Pump(400);
    w.MouseWheel(mid, new Vector(0, 0.4), RawInputModifiers.None); Pump(20);
    w.MouseWheel(mid, new Vector(0, 0.7), RawInputModifiers.None); Pump(150);
    Check.Equal(1, canvas.CurrentPage, "small steps up add up to one page back");
    Key1(w, Key.Escape, PhysicalKey.Escape, null);
    Check.That(WaitFor(() => w.WindowState != WindowState.FullScreen, 2000), "Esc leaves full screen");
});

Step("10. Rotate, undo, rotate (saved directly)", () =>
{
    var sess = Session(w)!;
    var canvas = Field<PdfCanvas>(w, "_canvas");
    canvas.FitPage(0); Pump(300);
    var before = sess.Doc.PageSizes[sess.Order[0]];
    Key1(w, Key.R, PhysicalKey.R, "r", RawInputModifiers.Control);
    Check.That(WaitFor(() => sess.IsDirty), "Ctrl+R: page rotated");
    var after = sess.Doc.PageSizes[sess.Order[0]];
    Check.That(Math.Abs(after.Width - before.Height) < 0.5, "page is now portrait", $"{before} -> {after}");
    Check.That(File.ReadAllBytes(sess.Path).SequenceEqual(sess.DiskBytes), "saved to the file");
    Check.Equal(Sv("Sida 1 roterad · sparat  Ångra", "Page 1 rotated · saved  Undo"), Toast(w), "toast");
    Shot(w, "15-rotated");
    Key1(w, Key.Z, PhysicalKey.Z, "z", RawInputModifiers.Control);
    Check.That(WaitFor(() => !sess.IsDirty), "undo: back as before");
    Key1(w, Key.R, PhysicalKey.R, "r", RawInputModifiers.Control | RawInputModifiers.Shift);
    Check.That(WaitFor(() => sess.IsDirty), "Ctrl+Shift+R: rotated the other way");
    using var re = DocumentSession.Open(sess.Path);
    Check.That(Math.Abs(re.Doc.PageSizes[0].Width - before.Height) < 0.5, "file on disk has the rotated page");
});

Step("11. Sketching: pen and text, also in full screen", () =>
{
    var sess = Session(w)!;
    var canvas = Field<PdfCanvas>(w, "_canvas");
    var bar = Field<Border>(w, "_sketchBar");
    var disk = File.ReadAllBytes(sess.Path);
    canvas.FitPage(1); Pump(400);
    var cc = canvas.TranslatePoint(new Point(0, 0), w)!.Value + new Vector(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2);
    Key1(w, Key.P, PhysicalKey.P, "p");
    Check.Equal(Tool.Pen, canvas.Tool, "P selects the pen");
    Check.That(!bar.IsVisible, "no full-screen bar in a normal window");
    w.MouseMove(cc, RawInputModifiers.None); Pump(30);
    w.MouseDown(cc, MouseButton.Left, RawInputModifiers.None); Pump(30);
    for (int i = 1; i <= 30; i++)
    {
        var a = i / 30.0 * Math.PI;
        w.MouseMove(cc + new Vector(-120 * Math.Cos(a) + 120, -70 * Math.Sin(a)), RawInputModifiers.LeftMouseButton); Pump(15);
    }
    w.MouseUp(cc + new Vector(240, 0), MouseButton.Left, RawInputModifiers.None); Pump(100);
    Key1(w, Key.T, PhysicalKey.T, "t");
    Click(w, cc + new Vector(-40, 60));
    w.KeyTextInput("Move the wall here?"); Pump(100);
    Shot(w, "16-sketch-typing");
    Key1(w, Key.Enter, PhysicalKey.Enter, null);
    Check.Equal(2, sess.Measurements.Count(m => m.IsSketch), "pen stroke + text");
    Check.Equal("Move the wall here?", sess.Measurements.LastOrDefault(m => m.Kind == MeasureKind.Text)?.Text, "text typed");
    Shot(w, "17-sketch");

    Key1(w, Key.F11, PhysicalKey.F11, null);
    Check.That(WaitFor(() => w.WindowState == WindowState.FullScreen, 2000), "F11: full screen");
    Key1(w, Key.P, PhysicalKey.P, "p");
    Check.That(bar.IsVisible && bar.Opacity > 0, "full screen: sketch bar shown while the pen is selected");
    w.MouseMove(cc + new Vector(0, 120), RawInputModifiers.None); Pump(30);
    w.MouseDown(cc + new Vector(0, 120), MouseButton.Left, RawInputModifiers.None); Pump(30);
    for (int i = 1; i <= 10; i++) { w.MouseMove(cc + new Vector(20 * i, 120 + (i % 2) * 10), RawInputModifiers.LeftMouseButton); Pump(15); }
    w.MouseUp(cc + new Vector(200, 120), MouseButton.Left, RawInputModifiers.None); Pump(100);
    Shot(w, "18-sketch-fullscreen");
    Check.Equal(3, sess.Measurements.Count(m => m.IsSketch), "drawing works in full screen");
    Key1(w, Key.Z, PhysicalKey.Z, "z", RawInputModifiers.Control); Pump(100);
    Check.Equal(2, sess.Measurements.Count(m => m.IsSketch), "Ctrl+Z removes the last stroke");
    Key1(w, Key.Escape, PhysicalKey.Escape, null); Pump(200);
    Check.Equal(Tool.Pan, canvas.Tool, "Esc 1: pen put away, still full screen");
    Check.Equal(WindowState.FullScreen, w.WindowState, "Esc 1: still full screen");
    w.MouseMove(new Point(w.Bounds.Width / 2, 10), RawInputModifiers.None); Pump(300);
    Check.That(bar.Opacity > 0, "mouse at the top edge: bar drops down");
    Shot(w, "19-bar-dropped-down");
    Key1(w, Key.Escape, PhysicalKey.Escape, null);
    Check.That(WaitFor(() => w.WindowState != WindowState.FullScreen, 2000), "Esc 2: full screen ends");
    Check.That(File.ReadAllBytes(sess.Path).SequenceEqual(disk), "sketches never touch the file");
});

Step("12. Text search", () =>
{
    var sess = Session(w)!;
    var canvas = Field<PdfCanvas>(w, "_canvas");
    canvas.FitPage(0); Pump(300);
    Key1(w, Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
    var box = Field<TextBox>(w, "_searchBox");
    var count = Field<TextBlock>(w, "_searchCount");
    Check.That(Field<Border>(w, "_searchBar").IsVisible && box.IsFocused, "Ctrl+F: search box open and focused");
    w.KeyTextInput(TestPdf.SearchWord); Pump(200);
    Key1(w, Key.Enter, PhysicalKey.Enter, null); // (timers don't run without a screen: Enter starts the search)
    var hits = Field<List<SearchHit>>(w, "_hits");
    Check.That(WaitFor(() => Field<List<SearchHit>>(w, "_hits").Count == TestPdf.SearchHits, 3000), $"{TestPdf.SearchHits} hits",
        Field<List<SearchHit>>(w, "_hits").Count.ToString());
    Check.Equal(L.F("{0} of {1}", 1, TestPdf.SearchHits), count.Text, "counter shows the first hit");
    Shot(w, "20-search");
    Key1(w, Key.Enter, PhysicalKey.Enter, null); Pump(200);
    Check.Equal(L.F("{0} of {1}", 2, TestPdf.SearchHits), count.Text, "Enter: next hit");
    Shot(w, "21-search-next");
    Key1(w, Key.Enter, PhysicalKey.Enter, null, RawInputModifiers.Shift); Pump(200);
    Check.Equal(L.F("{0} of {1}", 1, TestPdf.SearchHits), count.Text, "Shift+Enter: previous hit");
    box.Text = "xyzzyqq"; Pump(200);
    Key1(w, Key.Enter, PhysicalKey.Enter, null);
    Check.That(WaitFor(() => count.Text == Sv("Inga träffar", "No matches"), 3000), "no match message", count.Text);
    Key1(w, Key.Escape, PhysicalKey.Escape, null); Pump(200);
    Check.That(!Field<Border>(w, "_searchBar").IsVisible, "Esc closes the search");
});

Step("13. Copy an image of the view, then save it", () =>
{
    var canvas = Field<PdfCanvas>(w, "_canvas");
    var saveDir = Path.Combine(outDir, "saved-images");
    if (Directory.Exists(saveDir)) Directory.Delete(saveDir, true);
    Environment.SetEnvironmentVariable("FUNKIS_SCREENSHOTS", saveDir);
    canvas.FitPage(1); Pump(600);               // page 2 has the sketches from step 11
    w.MouseMove(new Point(700, 400), RawInputModifiers.None); Pump(100);
    Key1(w, Key.C, PhysicalKey.C, "c", RawInputModifiers.Control);
    var img = WaitFor(() => w.LastImage != null || w.LastSavedImage != null, 3000) ? w.LastImage : null;
    Check.That(img != null, "Ctrl+C makes an image");
    if (img == null) return;
    var scale = w.RenderScaling;
    Check.That(img.PixelSize.Width <= canvas.Bounds.Width * scale + 1 && img.PixelSize.Height <= canvas.Bounds.Height * scale + 1
        && img.PixelSize.Width > 100 && img.PixelSize.Height > 100, "image is the visible page area", img.PixelSize.ToString());
    img.Save(Path.Combine(outDir, "22-copied-image.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    if (w.LastSavedImage == null)
    {
        Check.Equal(Sv("Bilden kopierad  Spara", "Image copied  Save"), Toast(w), "toast offers to save");
        Shot(w, "22-copied-toast");
        Field<Action>(w, "_toastDo")();          // click "Save"
    }
    else Console.WriteLine("  (no clipboard without a screen: saved straight away)");
    var saved = w.LastSavedImage;
    Check.That(saved != null && File.Exists(saved) && Path.GetDirectoryName(saved) == saveDir, "saved in the screenshots folder", saved);
    Check.That(saved != null && Path.GetFileName(saved).StartsWith("doc – " + L.F("page {0}", 2)), "file name: PDF name and page", saved);
    Check.Equal(Sv("Sparad i Skärmbilder  Visa", "Saved in Screenshots  Show"), Toast(w), "toast offers to show it");
    Check.That(File.ReadAllBytes(pdf).Length > 0 && Session(w)!.DiskBytes.AsSpan().SequenceEqual(File.ReadAllBytes(pdf)), "the PDF is untouched");
});

Step("14. An unexpected error doesn't close the program", () =>
{
    int reports = Directory.GetFiles(logs, "crash-*.txt").Length;
    Dispatcher.UIThread.Post(() => throw new InvalidOperationException("test error from the UI thread"));
    Check.That(WaitFor(() => w.OwnedWindows.Count > 0, 3000), "a message is shown");
    var dlg = w.OwnedWindows.FirstOrDefault();
    Check.Equal(Sv("Något gick fel", "Something went wrong"), dlg?.Title, "message title");
    if (dlg != null) Shot(dlg, "23-error-dialog");
    var newReports = Directory.GetFiles(logs, "crash-*.txt").Length - reports;
    Check.Equal(1, newReports, "a report is written");
    var last = Directory.GetFiles(logs, "crash-*.txt").OrderBy(File.GetLastWriteTimeUtc).Last();
    Check.That(File.ReadAllText(last).Contains("test error from the UI thread"), "the report has the error");
    Check.That(File.ReadAllText(last).Contains("opened doc.pdf"), "the report has what happened before (file names only)");
    Check.That(!File.ReadAllText(last).Contains(work), "no full paths in the breadcrumbs");
    if (dlg != null) Key1(dlg, Key.Enter, PhysicalKey.Enter, null);
    Check.That(WaitFor(() => w.OwnedWindows.Count == 0, 2000), "message closed with Enter");
    Check.That(w.IsVisible && Session(w) != null, "the window and file are still open");
    // A failing action (a task nobody waits for) is caught the same way.
    Crash.Fire(Task.Run(() => throw new FormatException("test error from an action")));
    Check.That(WaitFor(() => w.OwnedWindows.Count > 0, 3000), "failing action: message shown");
    foreach (var o in w.OwnedWindows.ToList()) o.Close();
    Pump(200);
});

Step("15. About: version, licence, no warranty (F1)", () =>
{
    Key1(w, Key.F1, PhysicalKey.F1, null);
    Check.That(WaitFor(() => w.OwnedWindows.Count > 0, 3000), "F1 opens About");
    var dlg = w.OwnedWindows.FirstOrDefault();
    Check.Equal(Sv("Om Funkis PDF", "About Funkis PDF"), dlg?.Title, "title");
    if (dlg != null) Shot(dlg, "24-about");
    foreach (var res in new[] { "LICENSE", "THIRD-PARTY-NOTICES.txt" })
    {
        using var s = typeof(MainWindow).Assembly.GetManifestResourceStream(res);
        Check.That(s != null && s.Length > 10_000, $"{res} is built into the program");
    }
    if (dlg != null) Key1(dlg, Key.Enter, PhysicalKey.Enter, null);
    Check.That(WaitFor(() => w.OwnedWindows.Count == 0, 2000), "Enter closes it");
});

Step("16. Print: asked only when the drawing is larger than the paper", () =>
{
    // The Windows print dialog can't run here, so the question that follows it is opened directly.
    _ = PaperTooSmallDialog.Show(w, "A1 (841 × 594 mm)", "A3 (420 × 297 mm)", 1, 1);
    Check.That(WaitFor(() => w.OwnedWindows.Count > 0, 3000), "the question is shown");
    var dlg = w.OwnedWindows.FirstOrDefault();
    Check.Equal(Sv("Skriv ut", "Print"), dlg?.Title, "title");
    var buttons = dlg?.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ToList() ?? [];
    Check.That(buttons.Contains(Sv("Förminska till papperet", "Shrink to the paper")) && buttons.Contains(Sv("Skriv ut i 100 %", "Print at 100 %")),
        "choices: shrink or 100 %", string.Join(" | ", buttons));
    if (dlg != null) Shot(dlg, "25-print-paper-too-small");
    if (dlg != null) Key1(dlg, Key.Escape, PhysicalKey.Escape, null);
    Check.That(WaitFor(() => w.OwnedWindows.Count == 0, 2000), "Esc cancels");
});

Crash.Stop();
Check.That(!File.Exists(Path.Combine(logs, "running")), "normal exit removes the marker");
Console.WriteLine($"Screenshots: {outDir}");
return Check.Finish();
