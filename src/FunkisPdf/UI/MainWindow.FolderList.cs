using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FunkisPdf.Pdf;

namespace FunkisPdf.UI;

/// <summary>
/// The list of PDF files in the folder, opened from "Choose another PDF in the same folder" in the toolbar: a preview of each file's first page,
/// its name, page count and when it was changed. Type to filter, arrows and Enter to open, Esc to close.
/// Previews are drawn in the background (nearest the current file first) and kept while the program runs.
/// </summary>
public sealed partial class MainWindow
{
    const double ThumbW = 112, ThumbH = 80;

    Popup _folderPopup = null!;
    Border _folderButton = null!;
    TextBox _folderFilter = null!;
    StackPanel _folderRowsPanel = null!;
    TextBlock _folderCount = null!;
    readonly List<(string Path, Border Row, Image Thumb, TextBlock Meta)> _folderRows = [];
    List<string> _folderListFiles = [];
    int _folderSel = -1;
    CancellationTokenSource? _thumbCts;

    sealed record FolderThumb(Bitmap? Image, int Pages);

    // Key: path, last write time, size – a file changed on disk gets a new preview.
    static readonly Dictionary<(string, DateTime, long), FolderThumb> ThumbCache = new();
    static readonly LinkedList<(string, DateTime, long)> ThumbOrder = new();
    const int MaxCachedThumbs = 400;

    Control BuildFileButton()
    {
        var chevron = new Glyph(Icons.Down, 14) { Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 1, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Glyph(Icons.File, 16) { Foreground = Pal.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(new TextBlock { Text = L.T("Choose another PDF in the same folder"), FontSize = 13, Foreground = Pal.Text, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_folderPos); // "3 of 15"
        row.Children.Add(chevron);
        var button = _folderButton = new Border
        {
            Child = row, Padding = new Thickness(6, 4), CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(button, L.T("← → on the keyboard go to the previous / next file"));
        button.PointerEntered += (_, _) => button.Background = Pal.Hover;
        button.PointerExited += (_, _) => button.Background = Brushes.Transparent;
        button.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (_folderPopup.IsOpen) _folderPopup.IsOpen = false; else ShowFolderList();
        };

        _folderFilter = new TextBox { FontSize = 13, PlaceholderText = L.T("Filter by name"), VerticalAlignment = VerticalAlignment.Center };
        _folderFilter.TextChanged += (_, _) => FillFolderRows();
        _folderCount = new TextBlock { FontSize = 12, Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
        var head = new DockPanel { Margin = new Thickness(4, 2, 4, 8) };
        DockPanel.SetDock(_folderCount, Dock.Right);
        head.Children.Add(_folderCount);
        head.Children.Add(_folderFilter);
        _folderRowsPanel = new StackPanel { Spacing = 2 };
        var scroll = new ScrollViewer { Content = _folderRowsPanel, MaxHeight = 560, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var body = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        body.Children.Add(head);
        body.Children.Add(scroll);
        var frame = new Border
        {
            Child = body, Width = 460, Padding = new Thickness(6),
            Background = Pal.Chrome, BorderBrush = Pal.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), BoxShadow = BoxShadows.Parse("0 4 16 0 #33000000"),
            Margin = new Thickness(0, 0, 12, 12), // room for the shadow
        };
        frame.AddHandler(KeyDownEvent, FolderListKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        _folderPopup = new Popup
        {
            Child = frame, PlacementTarget = button, Placement = PlacementMode.BottomEdgeAlignedLeft,
            VerticalOffset = 4, IsLightDismissEnabled = true,
        };
        _folderPopup.Closed += (_, _) => { _thumbCts?.Cancel(); _thumbCts = null; };

        var holder = new Panel();
        holder.Children.Add(button);
        holder.Children.Add(_folderPopup);
        return holder;
    }

    void ShowFolderList()
    {
        if (_s == null) return;
        _folderListFiles = FolderFiles(_s.Path, maxAgeSeconds: 0);
        _folderFilter.Text = "";
        FillFolderRows();
        _folderPopup.MaxHeight = Math.Max(200, Bounds.Height - 80);
        _folderPopup.IsOpen = true;
        Crash.Note($"folder list: {_folderListFiles.Count} files");
        Dispatcher.UIThread.Post(() =>
        {
            _folderFilter.Focus();
            if (_folderSel >= 0 && _folderSel < _folderRows.Count) _folderRows[_folderSel].Row.BringIntoView();
        }, DispatcherPriority.Loaded);
        StartFolderThumbs();
    }

    void FillFolderRows()
    {
        var filter = _folderFilter.Text?.Trim() ?? "";
        var files = _folderListFiles.Where(f => filter.Length == 0 || Path.GetFileName(f).Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _folderRowsPanel.Children.Clear();
        _folderRows.Clear();
        foreach (var f in files)
        {
            var thumb = new Image { Stretch = Stretch.Uniform, Width = ThumbW, Height = ThumbH };
            var thumbBox = new Border
            {
                Child = thumb, Width = ThumbW + 2, Height = ThumbH + 2, Background = Pal.Canvas,
                BorderBrush = Pal.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), ClipToBounds = true,
            };
            var name = new TextBlock
            {
                Text = Path.GetFileName(f), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Pal.Text,
                TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var meta = new TextBlock { FontSize = 12, Foreground = Pal.TextMuted, Margin = new Thickness(0, 3, 0, 0) };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };
            text.Children.Add(name);
            text.Children.Add(meta);
            var grid = new DockPanel();
            DockPanel.SetDock(thumbBox, Dock.Left);
            grid.Children.Add(thumbBox);
            grid.Children.Add(text);
            var row = new Border { Child = grid, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            var path = f;
            row.PointerEntered += (_, _) => SelectFolderRow(_folderRows.FindIndex(r => r.Row == row), scroll: false);
            row.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) OpenFromFolderList(path); };
            _folderRows.Add((f, row, thumb, meta));
            _folderRowsPanel.Children.Add(row);
            ApplyThumb(_folderRows.Count - 1);
        }
        _folderCount.Text = filter.Length == 0 ? L.F("{0} PDF files", _folderListFiles.Count) : L.F("{0} of {1}", files.Count, _folderListFiles.Count);
        if (files.Count == 0) _folderRowsPanel.Children.Add(new TextBlock { Text = L.T("No files match."), Foreground = Pal.TextMuted, FontSize = 13, Margin = new Thickness(8, 6) });
        var current = _s == null ? -1 : _folderRows.FindIndex(r => SamePath(r.Path, _s.Path));
        SelectFolderRow(filter.Length == 0 ? current : (_folderRows.Count > 0 ? 0 : -1), scroll: filter.Length > 0);
    }

    void SelectFolderRow(int i, bool scroll)
    {
        _folderSel = i;
        for (int k = 0; k < _folderRows.Count; k++)
        {
            bool isCurrent = _s != null && SamePath(_folderRows[k].Path, _s.Path);
            _folderRows[k].Row.Background = k == i ? Pal.Hover : isCurrent ? Pal.AccentBg : Brushes.Transparent;
            _folderRows[k].Row.BorderBrush = isCurrent ? Pal.Accent : null;
            _folderRows[k].Row.BorderThickness = new Thickness(isCurrent ? 1 : 0);
        }
        if (scroll && i >= 0 && i < _folderRows.Count) _folderRows[i].Row.BringIntoView();
    }

    void FolderListKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: SelectFolderRow(Math.Min(_folderRows.Count - 1, _folderSel + 1), true); break;
            case Key.Up: SelectFolderRow(Math.Max(0, _folderSel - 1), true); break;
            case Key.PageDown: SelectFolderRow(Math.Min(_folderRows.Count - 1, _folderSel + 5), true); break;
            case Key.PageUp: SelectFolderRow(Math.Max(0, _folderSel - 5), true); break;
            case Key.Enter when _folderSel >= 0 && _folderSel < _folderRows.Count: OpenFromFolderList(_folderRows[_folderSel].Path); break;
            case Key.Escape: _folderPopup.IsOpen = false; break;
            default: return;
        }
        e.Handled = true;
    }

    void OpenFromFolderList(string path)
    {
        _folderPopup.IsOpen = false;
        if (_s != null && SamePath(path, _s.Path)) return;
        Crash.Fire(Load(path));
    }

    // ---------- Previews ----------

    static (string, DateTime, long)? ThumbKey(string path)
    {
        try { var fi = new FileInfo(path); return fi.Exists ? (Path.GetFullPath(path), fi.LastWriteTimeUtc, fi.Length) : null; }
        catch (Exception) { return null; }
    }

    static FolderThumb? CachedThumb(string path)
    {
        if (ThumbKey(path) is not { } key) return null;
        lock (ThumbCache) return ThumbCache.GetValueOrDefault(key);
    }

    void ApplyThumb(int i)
    {
        var (path, _, img, meta) = _folderRows[i];
        var t = CachedThumb(path);
        img.Source = t?.Image;
        string changed = "";
        try { changed = File.GetLastWriteTime(path).ToString("g", CultureInfo.CurrentCulture); } catch (Exception) { }
        meta.Text = t == null ? changed
            : (t.Pages == 1 ? L.T("1 page") : t.Pages > 1 ? L.F("{0} pages", t.Pages) : L.T("Could not be read")) + (changed.Length > 0 ? " · " + changed : "");
    }

    void StartFolderThumbs()
    {
        _thumbCts?.Cancel();
        var cts = _thumbCts = new CancellationTokenSource();
        double scaling = RenderScaling;
        // Nearest the current file first: those are the ones visible when the list opens.
        int cur = _s == null ? 0 : Math.Max(0, _folderListFiles.FindIndex(f => SamePath(f, _s.Path)));
        var todo = _folderListFiles.Select((f, i) => (f, d: Math.Abs(i - cur))).OrderBy(x => x.d).Select(x => x.f)
            .Where(f => CachedThumb(f) == null).ToList();
        if (todo.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var f in todo)
            {
                if (cts.IsCancellationRequested) return;
                if (ThumbKey(f) is not { } key) continue;
                var thumb = MakeThumb(f, scaling);
                lock (ThumbCache)
                {
                    ThumbCache[key] = thumb;
                    ThumbOrder.AddLast(key);
                    while (ThumbOrder.Count > MaxCachedThumbs) { ThumbCache.Remove(ThumbOrder.First!.Value); ThumbOrder.RemoveFirst(); }
                }
                Dispatcher.UIThread.Post(() =>
                {
                    int i = _folderRows.FindIndex(r => r.Path == f);
                    if (i >= 0) ApplyThumb(i);
                }, DispatcherPriority.Background);
            }
        });
    }

    static FolderThumb MakeThumb(string path, double scaling)
    {
        try
        {
            using var doc = PdfDoc.Load(Model.DocumentSession.ReadShared(path));
            var sz = doc.PageSizes[0];
            var sc = Math.Min(ThumbW / sz.Width, ThumbH / sz.Height) * scaling;
            int w = Math.Max(1, (int)(sz.Width * sc)), h = Math.Max(1, (int)(sz.Height * sc));
            var px = doc.Render(0, sc, 0, 0, w, h);
            return new FolderThumb(px == null ? null : RenderService.ToBitmap(px, w, h), doc.PageCount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfException) { return new FolderThumb(null, 0); }
    }

    // ---------- Arrows at the edges of the drawing (as in the Windows photo viewer) ----------

    Border _edgePrev = null!, _edgeNext = null!;
    const double EdgeZone = 120;

    /// <summary>Round previous/next buttons over the drawing's left and right edges; shown while the mouse is near them.</summary>
    void AddEdgeArrows(Panel center)
    {
        Border Arrow(string icon, int delta, HorizontalAlignment side)
        {
            var b = new Border
            {
                Child = new Glyph(icon, 22) { Foreground = Pal.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
                Background = Pal.Chrome, BorderBrush = Pal.Line, BorderThickness = new Thickness(1),
                BoxShadow = BoxShadows.Parse("0 2 10 0 #33000000"),
                HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18), Cursor = new Cursor(StandardCursorType.Hand),
                Opacity = 0, IsHitTestVisible = false,
                Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }],
            };
            b.PointerEntered += (_, _) => b.Background = Pal.Hover;
            b.PointerExited += (_, _) => b.Background = Pal.Chrome;
            b.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(b).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Crash.Fire(Navigate(delta));
            };
            center.Children.Add(b);
            return b;
        }
        _edgePrev = Arrow(Icons.Prev, -1, HorizontalAlignment.Left);
        _edgeNext = Arrow(Icons.Next, +1, HorizontalAlignment.Right);
        center.AddHandler(PointerMovedEvent, (_, e) => UpdateEdgeArrows(e.GetPosition(center).X, center.Bounds.Width),
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        center.PointerExited += (_, _) => UpdateEdgeArrows(-1, 0);
    }

    void UpdateEdgeArrows(double x, double width)
    {
        bool can = _s != null && !_presenting && !_loading && _canvas.Tool == Tool.Pan && _folderButton.IsVisible;
        bool left = can && x >= 0 && x < EdgeZone, right = can && x >= 0 && x > width - EdgeZone;
        foreach (var (b, show, delta) in new[] { (_edgePrev, left, -1), (_edgeNext, right, +1) })
        {
            if (show && !b.IsHitTestVisible && _s != null)
            {
                var files = FolderFiles(_s.Path, maxAgeSeconds: 10);
                int pos = files.FindIndex(p => SamePath(p, _s.Path));
                if (pos >= 0 && files.Count > 1)
                {
                    var name = Path.GetFileName(files[((pos + delta) % files.Count + files.Count) % files.Count]);
                    ToolTip.SetTip(b, delta < 0 ? L.F("Previous: {0} (←)", name) : L.F("Next: {0} (→)", name));
                }
            }
            b.Opacity = show ? 1 : 0;
            b.IsHitTestVisible = show;
        }
    }
}
