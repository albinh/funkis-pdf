using Avalonia.Animation;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FunkisPdf.Model;
using FunkisPdf.Pdf;

namespace FunkisPdf.UI;

public sealed partial class MainWindow : Window
{
    const string AppName = "Funkis PDF";

    readonly RenderService _rs = new();
    readonly PdfCanvas _canvas;
    readonly ThumbnailList _thumbs;
    readonly ScrollViewer _thumbScroll;
    DocumentSession? _s;

    // Toolbar and status bar (rebuilt when the theme changes)
    ToolButton _btnSidebar = null!, _btnUndo = null!, _btnRedo = null!, _btnRotate = null!, _btnPrint = null!;
    readonly Dictionary<Tool, ToolButton> _toolBtns = new();
    TextBlock _zoomText = null!, _folderPos = null!;
    (string Dir, List<string> Files, DateTime Read)? _folderCache;

    /// <summary>All open windows (one per file).</summary>
    static readonly List<MainWindow> Windows = [];
    TextBlock _scaleText = null!, _pageText = null!, _infoText = null!, _lockText = null!;
    Glyph _lockGlyph = null!;
    Border _sidebar = null!, _toolbarBorder = null!, _statusBorder = null!;
    bool _presenting;
    WindowState _stateBeforePresenting;
    Tool _toolBeforePresenting;
    Control _emptyState = null!;
    Border _sketchBar = null!;
    Border _toast = null!;
    Border _searchBar = null!;
    TextBox _searchBox = null!;
    TextBlock _searchCount = null!;
    TextSearch? _search;
    List<SearchHit> _hits = [];
    int _hitIdx = -1;
    CancellationTokenSource? _searchCts;
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    TextBlock _toastText = null!, _toastAction = null!;
    Action? _toastDo;
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    ToolButton _sketchPen = null!, _sketchText = null!;
    bool _sidebarVisible = true;

    // File watching
    FileSystemWatcher? _watcher;
    readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    (DateTime Time, long Len) _stamp;
    int _reloadAttempts;
    string? _flash;

    double _lastUsedN;
    Tool _toolBeforeCalibrate = Tool.Length;

    public MainWindow(string? path)
    {
        Title = AppName;
        Width = 1280;
        Height = 860;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _canvas = new PdfCanvas(_rs);
        _thumbs = new ThumbnailList(_rs);
        _thumbScroll = new ScrollViewer
        {
            Content = _thumbs,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _thumbScroll.ScrollChanged += (_, _) => _thumbs.ScrolledOrResized();
        _thumbScroll.SizeChanged += (_, _) => _thumbs.ScrolledOrResized();

        _canvas.ViewChanged += UpdateStatus;
        _canvas.MeasurementsChanged += UpdateStatus;
        _canvas.EnsureScale = EnsureScale;
        _canvas.CalibrationMeasured = OnCalibrationMeasured;
        _thumbs.PageActivated += i => _canvas.ScrollToPage(i);
        _thumbs.MoveRequested += (order, sel) => Crash.Fire(ChangeOrder(order, sel, Pages(sel.Select(i => _s!.Order.IndexOf(order[i])), "Page {0} moved", "{0} pages moved")));
        _thumbs.ContextMenu = BuildThumbMenu();

        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); Crash.Fire(ReloadCheck()); };
        _pollTimer.Tick += (_, _) => PollFile();
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); _flash = null; UpdateStatus(); };

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _toastTimer.Tick += (_, _) => HideToast();
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RunSearch(); };
        _barTimer.Tick += (_, _) => { _barTimer.Stop(); _barPeek = PointerNearTop(); UpdateSketchBar(); };
        KeyUp += (_, e) =>
        {
            if (e.Key == Key.Space) _canvas.SpaceDown = false;
            if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) { _canvas.ModifiersChanged(e.KeyModifiers); e.Handled = true; }
        };
        Windows.Add(this);
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico") is { } ico) Icon = new WindowIcon(ico);
        // Most recently active window last in the list: new windows are placed next to it.
        Activated += (_, _) => { Windows.Remove(this); Windows.Add(this); };

        ActualThemeVariantChanged += (_, _) => BuildUi();
        BuildUi();

        if (!string.IsNullOrEmpty(path))
            Opened += (_, _) => Crash.Fire(Load(path));
        Opened += (_, _) => ShowPreviousCrash();

        // Startup timing: FUNKIS_TIMING=<file> writes ms from process start to the first rendered frame.
        if (Environment.GetEnvironmentVariable("FUNKIS_TIMING") is { Length: > 0 } timingFile)
        {
            void Report()
            {
                var ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                File.AppendAllText(timingFile, $"{ms:0}\n");
                Dispatcher.UIThread.Post(Close, DispatcherPriority.Background);
            }
            Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_s == null && path != null) { Dispatcher.UIThread.Post(Report, DispatcherPriority.Background); return; }
                Report();
            }, DispatcherPriority.Background);
        }
    }

    // =====================================================================
    // Interface
    // =====================================================================

    void BuildUi()
    {
        // Detach the persistent controls from any previous tree.
        (_canvas.Parent as Panel)?.Children.Remove(_canvas);
        if (_thumbScroll.Parent is Border tb) tb.Child = null;

        Background = Pal.Chrome;

        // --- Toolbar ---
        _btnSidebar = new ToolButton(Icons.Sidebar, L.T("Show/hide page panel (Ctrl+B)"));
        _btnSidebar.Click += ToggleSidebar;
        var btnOpen = new ToolButton(Icons.Open, L.T("Open (Ctrl+O)"));
        btnOpen.Click += () => Crash.Fire(OpenDialog());
        _btnPrint = new ToolButton(Icons.Print, L.T("Print (Ctrl+P)\nPrints at 100 %, so drawings keep their scale. If a page is larger than the paper, you are asked whether to shrink it."));
        _btnPrint.Click += () => Crash.Fire(Print());
        _btnUndo = new ToolButton(Icons.Undo, L.T("Undo (Ctrl+Z)"));
        _btnUndo.Click += () => Crash.Fire(Undo());
        _btnRedo = new ToolButton(Icons.Redo, L.T("Redo (Ctrl+Y)"));
        _btnRedo.Click += () => Crash.Fire(Redo());

        _folderPos = new TextBlock { FontSize = 12, Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_btnSidebar);
        left.Children.Add(Sep());
        left.Children.Add(btnOpen);
        left.Children.Add(_btnPrint);
        left.Children.Add(_btnUndo);
        left.Children.Add(_btnRedo);
        _btnRotate = new ToolButton(Icons.RotateCw, L.T("Rotate page clockwise (Ctrl+R)\nCtrl+Shift+R rotates counter-clockwise. Applies to the pages selected in the page panel."));
        _btnRotate.Click += () => Crash.Fire(RotateSelected(+1));
        left.Children.Add(_btnRotate);
        left.Children.Add(Sep());

        _toolBtns.Clear();
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        AddTool(right, Tool.Pan, Icons.Pan, L.T("Pan (V)"));
        right.Children.Add(Sep());
        AddTool(right, Tool.Length, Icons.Length, L.T("Measure length (L)\nClick points; double-click or press Enter to finish. Shift = straight line."));
        AddTool(right, Tool.Area, Icons.Area, L.T("Measure area (A)\nClick around the area; double-click or press Enter to close it."));
        AddTool(right, Tool.Calibrate, Icons.Calibrate, L.T("Scale and calibration (K)"));
        right.Children.Add(Sep());
        AddTool(right, Tool.Pen, Icons.Pen, L.T("Pen (P)\nDraw freely on the drawing. Shown here only – not saved to the file.\nCtrl+Z removes the last stroke."));
        AddTool(right, Tool.Text, Icons.Text, L.T("Text (T)\nClick and type. Shown here only – not saved to the file."));
        var shot = new ToolButton(Icons.Camera, L.T("Copy image of the view (Ctrl+C)\nWith measurements and sketches. Can then be saved in Screenshots."));
        shot.Click += () => Crash.Fire(CopyImage());
        right.Children.Add(shot);
        right.Children.Add(Sep());
        var zoomOut = new ToolButton(Icons.ZoomOut, L.T("Zoom out (Ctrl+−)"));
        zoomOut.Click += () => _canvas.ZoomBy(1 / 1.25);
        _zoomText = new TextBlock { FontSize = 12, Foreground = Pal.TextSecondary, MinWidth = 44, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(_zoomText, L.T("Click for 100 % (actual size)"));
        _zoomText.PointerPressed += (_, _) => _canvas.SetZoom(96.0 / 72.0);
        var zoomIn = new ToolButton(Icons.ZoomIn, L.T("Zoom in (Ctrl+Plus)"));
        zoomIn.Click += () => _canvas.ZoomBy(1.25);
        var fit = new ToolButton(Icons.Fit, L.T("Fit page (Ctrl+0)"));
        fit.Click += () => _canvas.FitPage();
        var fitW = new ToolButton(Icons.FitWidth, L.T("Fit width (Ctrl+2)"));
        fitW.Click += () => _canvas.FitWidth();
        right.Children.Add(zoomOut);
        right.Children.Add(_zoomText);
        right.Children.Add(zoomIn);
        right.Children.Add(fit);
        right.Children.Add(fitW);
        right.Children.Add(Sep());
        var present = new ToolButton(Icons.Present, L.T("Full screen for presenting (F11 or Ctrl+L)\nArrows/space change page, Esc exits."));
        present.Click += TogglePresentation;
        right.Children.Add(present);

        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };
        title.Children.Add(new Border { Width = 2 });
        title.Children.Add(BuildFileButton());

        var toolbar = new DockPanel { Height = 46, Margin = new Thickness(8, 0) };
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        toolbar.Children.Add(left);
        toolbar.Children.Add(right);
        toolbar.Children.Add(title);

        var toolbarBorder = new Border { Child = toolbar, Background = Pal.Chrome, BorderBrush = Pal.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        _toolbarBorder = toolbarBorder;

        // --- Status bar ---
        _scaleText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var scaleBox = new Border { Child = _scaleText, Padding = new Thickness(6, 2), CornerRadius = new CornerRadius(4), Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent };
        ToolTip.SetTip(scaleBox, L.T("Click to change the scale"));
        scaleBox.PointerEntered += (_, _) => scaleBox.Background = Pal.Hover;
        scaleBox.PointerExited += (_, _) => scaleBox.Background = Brushes.Transparent;
        scaleBox.PointerPressed += (_, _) => { if (_s != null) Crash.Fire(AskScale(_s.Order[_canvas.CurrentPage], fromStatus: true)); };
        _pageText = new TextBlock { FontSize = 12, Foreground = Pal.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        _infoText = new TextBlock { FontSize = 12, Foreground = Pal.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _lockGlyph = new Glyph(Icons.LockOpen, 14) { VerticalAlignment = VerticalAlignment.Center };
        _lockText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
        var lockPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent };
        ToolTip.SetTip(lockPanel, L.T("Page changes are saved directly to the file.\nClick to put the file back as it was when you opened it (can be undone)."));
        lockPanel.PointerPressed += (_, _) => { if (_s is { IsDirty: true } s) Crash.Fire(Edit(s.RestoreOriginal, null, L.T("Original restored"))); };
        lockPanel.Children.Add(_lockGlyph);
        lockPanel.Children.Add(_lockText);

        var status = new DockPanel { Height = 28, Margin = new Thickness(8, 0, 12, 0) };
        var statusLeft = new StackPanel { Orientation = Orientation.Horizontal };
        statusLeft.Children.Add(scaleBox);
        statusLeft.Children.Add(_pageText);
        DockPanel.SetDock(statusLeft, Dock.Left);
        DockPanel.SetDock(lockPanel, Dock.Right);
        var about = new TextBlock
        {
            Text = $"{AppName} {Crash.Version}", FontSize = 12, Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(about, L.T("About Funkis PDF, licence (F1)"));
        about.PointerPressed += (_, _) => Crash.Fire(ShowAbout());
        DockPanel.SetDock(about, Dock.Right);
        status.Children.Add(statusLeft);
        status.Children.Add(about);
        status.Children.Add(lockPanel);
        status.Children.Add(_infoText);
        var statusBorder = new Border { Child = status, Background = Pal.Chrome, BorderBrush = Pal.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        _statusBorder = statusBorder;

        // --- Page panel ---
        _sidebar = new Border
        {
            Width = 156,
            Background = Pal.Sidebar,
            BorderBrush = Pal.Line,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = _thumbScroll,
            IsVisible = _sidebarVisible,
        };

        // --- Empty state ---
        _emptyState = BuildEmptyState();

        var center = new Panel();
        center.Children.Add(_canvas);
        center.Children.Add(_emptyState);
        AddEdgeArrows(center);
        center.Children.Add(_sketchBar = BuildSketchBar());
        center.Children.Add(_toast = BuildToast());
        center.Children.Add(_searchBar = BuildSearchBar());

        var root = new DockPanel();
        DockPanel.SetDock(toolbarBorder, Dock.Top);
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        DockPanel.SetDock(_sidebar, Dock.Left);
        root.Children.Add(toolbarBorder);
        root.Children.Add(statusBorder);
        root.Children.Add(_sidebar);
        root.Children.Add(center);
        Content = root;

        _canvas.InvalidateVisual();
        _thumbs.InvalidateVisual();
        ApplyPresentationChrome();
        UpdateUi();
    }

    void TogglePresentation()
    {
        if (_s == null) return;
        _presenting = !_presenting;
        Crash.Note(_presenting ? "full screen" : "window");
        if (_presenting)
        {
            _stateBeforePresenting = WindowState;
            _toolBeforePresenting = _canvas.Tool;
            _canvas.CancelDraft();
            if (_canvas.Tool is not (Tool.Pen or Tool.Text)) _canvas.Tool = Tool.Pan;
            WindowState = WindowState.FullScreen;
        }
        else
        {
            WindowState = _stateBeforePresenting == WindowState.FullScreen ? WindowState.Normal : _stateBeforePresenting;
            if (_canvas.Tool is not (Tool.Pen or Tool.Text)) _canvas.Tool = _toolBeforePresenting;
        }
        ApplyPresentationChrome();
        if (_presenting) { _barPeek = true; _barTimer.Stop(); _barTimer.Start(); }
        else _barPeek = false;
        var page = _canvas.CurrentPage;
        // Wait until the window has its new size before fitting the page.
        Dispatcher.UIThread.Post(() => _canvas.FitPage(page), DispatcherPriority.Background);
        UpdateUi();
    }

    void ApplyPresentationChrome()
    {
        _toolbarBorder.IsVisible = !_presenting;
        _statusBorder.IsVisible = !_presenting;
        _sidebar.IsVisible = !_presenting && _sidebarVisible;
        _canvas.Presentation = _presenting;
    }

    void PresentPage(int delta)
    {
        if (_s == null) return;
        var target = Math.Clamp(_canvas.CurrentPage + delta, 0, _s.PageCount - 1);
        _canvas.FitPage(target);
    }

    void AddTool(Panel p, Tool tool, string icon, string tip)
    {
        var b = new ToolButton(icon, tip);
        b.Click += () => Crash.Fire(SelectTool(tool));
        _toolBtns[tool] = b;
        p.Children.Add(b);
    }

    static Control Sep() => new Border { Width = 1, Height = 20, Background = Pal.Line, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };

    Control BuildEmptyState()
    {
        var open = DialogKit.Btn(L.T("Open PDF…"), primary: true);
        open.HorizontalAlignment = HorizontalAlignment.Center;
        open.Click += (_, _) => Crash.Fire(OpenDialog());
        var p = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        p.Children.Add(new Glyph(Icons.File, 44) { Foreground = Pal.TextMuted, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = L.T("Open a drawing or a document"), FontSize = 16, Foreground = Pal.Text, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = L.T("The file is not locked while you view it."), FontSize = 13, Foreground = Pal.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(open);
        p.Children.Add(new TextBlock { Text = L.T("or drop a PDF here"), FontSize = 12, Foreground = Pal.TextMuted, HorizontalAlignment = HorizontalAlignment.Center });
        return new Border { Background = Pal.Canvas, Child = p };
    }

    // Full screen has no toolbar: instead a small, discreet bar at the top holds the sketch tools.
    Border BuildSketchBar()
    {
        var pen = new ToolButton(Icons.Pen, L.T("Pen (P)"), 30);
        pen.Click += () => Crash.Fire(SelectTool(_canvas.Tool == Tool.Pen ? Tool.Pan : Tool.Pen));
        var text = new ToolButton(Icons.Text, "Text (T)", 30);
        text.Click += () => Crash.Fire(SelectTool(_canvas.Tool == Tool.Text ? Tool.Pan : Tool.Text));
        var shot = new ToolButton(Icons.Camera, L.T("Copy image (Ctrl+C)"), 30);
        shot.Click += () => Crash.Fire(CopyImage());
        var clear = new ToolButton(Icons.Trash, L.T("Clear sketches on this page"), 30);
        clear.Click += ClearSketches;
        var close = new ToolButton(Icons.Close, L.T("Exit full screen (Esc)"), 30);
        close.Click += TogglePresentation;
        _sketchPen = pen; _sketchText = text;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(pen);
        row.Children.Add(text);
        row.Children.Add(new Border { Width = 1, Height = 18, Background = Pal.Line, Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(shot);
        row.Children.Add(clear);
        row.Children.Add(close);
        var bar = new Border
        {
            Child = row,
            Background = Pal.Chrome,
            BorderBrush = Pal.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(4),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 2 10 0 #33000000"),
            IsVisible = false,
            Opacity = 0,
            IsHitTestVisible = false,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }],
        };
        return bar;
    }

    // The full-screen bar: hidden, drops down when the mouse is at the top edge, and stays
    // as long as the pen or text tool is selected.
    bool _barPeek;
    readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };

    double _pointerY = double.MaxValue;

    bool PointerNearTop() => _pointerY < 40 || (_sketchBar.IsHitTestVisible && _pointerY < _sketchBar.Bounds.Bottom + 24);

    void UpdateSketchBar()
    {
        bool show = _presenting && (_barPeek || _canvas.Tool is Tool.Pen or Tool.Text);
        _sketchBar.Opacity = show ? 1 : 0;
        _sketchBar.IsHitTestVisible = show;
    }

    void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_presenting) return;
        _pointerY = e.GetPosition(this).Y;
        bool peek = PointerNearTop();
        if (peek == _barPeek || (!peek && _barTimer.IsEnabled)) return;
        _barPeek = peek;
        UpdateSketchBar();
    }

    // =====================================================================
    // Text search
    // =====================================================================

    Border BuildSearchBar()
    {
        var glyph = new Glyph(Icons.Search, 15) { Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
        var oldText = _searchBox?.Text;
        _searchBox = new TextBox
        {
            Width = 210, FontSize = 13, PlaceholderText = L.T("Search text"),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center, Text = oldText,
        };
        _searchBox.Resources["TextControlBackgroundFocused"] = Brushes.Transparent;
        _searchBox.Resources["TextControlBackgroundPointerOver"] = Brushes.Transparent;
        _searchBox.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        _searchBox.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _searchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            switch (e.Key)
            {
                case Key.Enter or Key.F3:
                    if (_searchTimer.IsEnabled) { _searchTimer.Stop(); RunSearch(shift ? -1 : 0); }
                    else SearchStep(shift ? -1 : 1);
                    break;
                case Key.Escape: CloseSearch(); break;
                case Key.F when e.KeyModifiers.HasFlag(KeyModifiers.Control): _searchBox.SelectAll(); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _searchCount = new TextBlock { FontSize = 12, Foreground = Pal.TextMuted, MinWidth = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
        var prev = new ToolButton(Icons.Up, L.T("Previous (Shift+Enter)"), 28);
        prev.Click += () => SearchStep(-1);
        var next = new ToolButton(Icons.Down, L.T("Next (Enter)"), 28);
        next.Click += () => SearchStep(+1);
        var close = new ToolButton(Icons.Close, L.T("Close (Esc)"), 28);
        close.Click += CloseSearch;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(glyph);
        row.Children.Add(_searchBox);
        row.Children.Add(_searchCount);
        row.Children.Add(prev);
        row.Children.Add(next);
        row.Children.Add(close);
        return new Border
        {
            Child = row,
            Background = Pal.Chrome,
            BorderBrush = Pal.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(4, 3),
            Margin = new Thickness(0, 12, 20, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 2 10 0 #26000000"),
            IsVisible = _searchBar?.IsVisible ?? false,
        };
    }

    void OpenSearch()
    {
        Crash.Note("search");
        if (_s == null) return;
        _searchBar.IsVisible = true;
        _searchBox.Focus();
        _searchBox.SelectAll();
        if (!string.IsNullOrWhiteSpace(_searchBox.Text) && _hits.Count == 0) RunSearch();
    }

    void CloseSearch()
    {
        _searchCts?.Cancel();
        _searchBar.IsVisible = false;
        _hits = [];
        _hitIdx = -1;
        _canvas.SetSearchHits(_hits, -1);
        _canvas.Focus();
    }

    /// <summary>Searches in the background. direction 0 = first hit from the page shown, -1 = last one before it.</summary>
    void RunSearch(int direction = 0, bool reveal = true)
    {
        _searchCts?.Cancel();
        var q = _searchBox.Text ?? "";
        if (_s == null || _search == null || q.Trim().Length == 0)
        {
            _hits = []; _hitIdx = -1;
            _canvas.SetSearchHits(_hits, -1);
            _searchCount.Text = "";
            return;
        }
        var cts = _searchCts = new CancellationTokenSource();
        var search = _search;
        var order = _s.Order.ToList();
        var fromPage = _canvas.CurrentPage;
        _searchCount.Text = L.T("Searching…");
        _searchCount.Foreground = Pal.TextMuted;
        Task.Run(() => search.Find(q, order, cts.Token), cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || t.IsFaulted || !ReferenceEquals(search, _search)) return;
            _hits = t.Result;
            if (_hits.Count == 0) _hitIdx = -1;
            else
            {
                int first = _hits.FindIndex(h => order.IndexOf(h.Page) >= fromPage);
                if (first < 0) first = 0;
                _hitIdx = direction < 0 ? (first - 1 + _hits.Count) % _hits.Count : first;
            }
            ShowHit(reveal);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void SearchStep(int delta)
    {
        if (_hits.Count == 0) { if (!string.IsNullOrWhiteSpace(_searchBox.Text)) RunSearch(delta < 0 ? -1 : 0); return; }
        _hitIdx = ((_hitIdx + delta) % _hits.Count + _hits.Count) % _hits.Count;
        ShowHit(true);
    }

    void ShowHit(bool reveal)
    {
        _canvas.SetSearchHits(_hits, _hitIdx);
        if (_hits.Count == 0)
        {
            _searchCount.Text = L.T("No matches");
            _searchCount.Foreground = Pal.Warning;
            return;
        }
        _searchCount.Text = L.F("{0} of {1}", _hitIdx + 1, _hits.Count);
        _searchCount.Foreground = Pal.TextSecondary;
        if (reveal) _canvas.RevealHit(_hits[_hitIdx]);
    }

    // Short notice at the bottom after a page edit: what happened, that it is saved, and Undo.
    Border BuildToast()
    {
        _toastText = new TextBlock { FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        _toastAction = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#8AB4F8")),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0),
            Cursor = new Cursor(StandardCursorType.Hand), Background = Brushes.Transparent,
        };
        _toastAction.PointerPressed += (_, e) => { e.Handled = true; var a = _toastDo; HideToast(); a?.Invoke(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_toastText);
        row.Children.Add(_toastAction);
        var t = new Border
        {
            Child = row,
            Background = new SolidColorBrush(Color.Parse("#2B2B29")),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 10),
            Margin = new Thickness(0, 0, 0, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            BoxShadow = BoxShadows.Parse("0 4 16 0 #40000000"),
            Opacity = 0,
            IsHitTestVisible = false,
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) }],
        };
        t.PointerEntered += (_, _) => _toastTimer.Stop();
        t.PointerExited += (_, _) => { if (t.IsHitTestVisible) _toastTimer.Start(); };
        return t;
    }

    void Toast(string text, string action, Action onAction)
    {
        _toastText.Text = text;
        _toastAction.Text = action;
        _toastDo = onAction;
        _toast.Opacity = 1;
        _toast.IsHitTestVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void HideToast()
    {
        _toastTimer.Stop();
        _toast.Opacity = 0;
        _toast.IsHitTestVisible = false;
        _toastDo = null;
    }

    /// <summary>Copies an image of the view (with measurements and sketches) and offers to save it in Screenshots.</summary>
    bool _printing;

    /// <summary>
    /// The Windows print dialog, then the pages as they are shown (the file on disk, which always matches) at
    /// 100 %, so drawings keep their scale. Only if a page is larger than the chosen paper are you asked whether
    /// to shrink it or cut it. Measurements and sketches are not printed. Printing runs in the background.
    /// </summary>
    async Task Print()
    {
        if (_s == null || _printing) return;
        var s = _s;
        _printing = true;
        Printing.Job? job = null;
        try
        {
            Crash.Note("print");
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            job = Printing.ShowDialog(hwnd, s.PageCount, _canvas.CurrentPage);
            if (job == null || job.Pages.Count == 0 || !ReferenceEquals(_s, s)) return;

            var scaling = PrintScaling.ActualSize;
            var paper = Printing.PaperSizeMm(job);
            var sizes = job.Pages.Select(i => s.Doc.PageSizes[s.Order[i]]).ToList();
            var larger = sizes.Where(z => !Printing.Fits(z, paper)).ToList();
            if (paper.Short > 0 && larger.Count > 0)
            {
                static string Name(Avalonia.Size z) => Printing.PaperName(z.Width * 25.4 / 72, z.Height * 25.4 / 72);
                var names = larger.Select(Name).Distinct().ToList();
                var pageName = names.Count == 1 ? names[0] : string.Join(", ", names.Take(3));
                var choice = await PaperTooSmallDialog.Show(this, pageName, Printing.PaperName(paper.Long, paper.Short), larger.Count, sizes.Count);
                if (choice == null) return;
                scaling = choice.Value;
            }

            var bytes = s.DiskBytes;
            var title = Path.GetFileName(s.Path);
            Flash(job.Pages.Count == 1 ? L.T("Printing 1 page…") : L.F("Printing {0} pages…", job.Pages.Count));
            // A document of its own, so switching file while printing doesn't matter.
            var j = job;
            var r = await Task.Run(() =>
            {
                using var doc = PdfDoc.Load(bytes);
                return Printing.Print(j, doc, title, scaling);
            });
            var sent = r.Pages == 1 ? L.F("1 page sent to {0}.", job.PrinterName) : L.F("{0} pages sent to {1}.", r.Pages, job.PrinterName);
            if (r.MinScale < 0.995) sent += " " + L.F("Shrunk to {0} %.", Math.Round(r.MinScale * 100));
            Flash(sent);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PdfException)
        {
            Log("print: " + ex.Message);
            await MessageDialog.Show(this, L.T("Could not print"), ex.Message, ["OK"]);
        }
        finally
        {
            job?.Dispose();
            _printing = false;
        }
    }

    async Task CopyImage()
    {
        Crash.Note("copy image");
        var bmp = _canvas.Snapshot(RenderScaling);
        if (bmp == null) return;
        int page = _canvas.CurrentPage + 1;
        var pdfPath = _s?.Path;
        LastImage = bmp;
        try
        {
            if (Clipboard is { } cb)
            {
                await cb.SetBitmapAsync(bmp);
                await cb.FlushAsync(); // keep it on the clipboard after the program closes
            }
        }
        catch (Exception ex)
        {
            // No clipboard: save straight away instead.
            Log("clipboard: " + ex.Message);
            SaveImage(bmp, pdfPath, page);
            return;
        }
        Toast(L.T("Image copied"), L.T("Save"), () => SaveImage(bmp, pdfPath, page));
    }

    void SaveImage(Avalonia.Media.Imaging.Bitmap bmp, string? pdfPath, int page)
    {
        string path;
        try
        {
            path = Screenshots.NewPath(pdfPath, page);
            bmp.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex)
        {
            Flash(L.T("Could not save the image.") + " " + ex.Message);
            return;
        }
        LastSavedImage = path;
        Toast(L.T("Saved in Screenshots"), L.T("Show"), () =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Exception) { }
        });
    }

    /// <summary>For the tests: the last image copied and the last file saved.</summary>
    public Avalonia.Media.Imaging.Bitmap? LastImage { get; private set; }
    public string? LastSavedImage { get; private set; }

    // =====================================================================
    // Unexpected errors
    // =====================================================================

    static bool _previousCrashShown;

    void ShowPreviousCrash()
    {
        if (_previousCrashShown || Crash.PreviousCrash is not string report) return;
        _previousCrashShown = true;
        Toast(L.T("Funkis PDF closed unexpectedly last time."), L.T("Show log"), () => OpenReport(report));
    }

    /// <summary>
    /// About: version, copyright, licence and no warranty (the "appropriate legal notices" GPLv3 asks an
    /// interactive program to show), with the full licence texts one click away.
    /// </summary>
    async Task ShowAbout()
    {
        Crash.Note("about");
        // Versions before 1.0 are betas.
        var version = Crash.Version.StartsWith("0.") ? L.F("{0} (beta)", Crash.Version) : Crash.Version;
        var text = L.F("Version {0}", version) + "\n\n"
            + L.T("A fast, uncluttered PDF reader for drawings.") + "\n\n"
            + "Copyright © 2026 Albin Holmgren\n\n"
            + L.T("Funkis PDF is free software: you may use, share and change it under the GNU General Public License, version 3 or later. It comes with absolutely no warranty.") + "\n\n"
            + L.T("Source code and more: funkispdf.se");
        var choice = await MessageDialog.Show(this, L.T("About Funkis PDF"), text, [L.T("Licences"), "funkispdf.se", "OK"], defaultIndex: 2);
        if (choice == 0) OpenLicences();
        else if (choice == 1) OpenReport("https://funkispdf.se");
    }

    /// <summary>Writes the licence texts (built into the exe) to a file and opens it in the text editor.</summary>
    static void OpenLicences()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FunkisPdf");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Licences.txt");
            using (var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(true)))
            {
                foreach (var name in new[] { "LICENSE", "THIRD-PARTY-NOTICES.txt" })
                {
                    using var s = typeof(MainWindow).Assembly.GetManifestResourceStream(name);
                    if (s == null) continue;
                    w.Write(new StreamReader(s).ReadToEnd());
                    w.Write("\n\n\n");
                }
            }
            OpenReport(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void OpenReport(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception) { }
    }

    static int _errorDialogs;
    static bool _errorDialogOpen;

    /// <summary>
    /// Catches errors on the UI thread so the program keeps running, and shows a short message.
    /// Call once at startup (after Crash.Start).
    /// </summary>
    public static void InstallErrorHandling()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Crash.Report(e.Exception, "UI");
        };
        Crash.Reported += (_, report) => Dispatcher.UIThread.Post(() => ShowErrorDialog(report));
    }

    static async void ShowErrorDialog(string report)
    {
        // One at a time, and not a flood if something keeps failing: the log has them all.
        if (_errorDialogOpen || _errorDialogs >= 3) return;
        var owner = Windows.LastOrDefault(w => w.IsVisible);
        if (owner == null) return;
        _errorDialogOpen = true;
        _errorDialogs++;
        try
        {
            var choice = await MessageDialog.Show(owner, L.T("Something went wrong"),
                L.T("Funkis PDF ran into an unexpected error. You can keep working – page changes are already saved in the file.\n\nA log has been saved so that the error can be found."),
                [L.T("Show log"), "OK"], defaultIndex: 1);
            if (choice == 0) OpenReport(report);
        }
        catch (Exception) { }
        finally { _errorDialogOpen = false; }
    }

    void ClearSketches()
    {
        var n = _canvas.ClearSketchesOnPage();
        Flash(n > 0 ? L.T("Sketches on this page removed.") : L.T("No sketches on this page."));
    }

    ContextMenu BuildThumbMenu()
    {
        var del = new MenuItem { Header = L.T("Delete page"), InputGesture = new KeyGesture(Key.Delete) };
        del.Click += (_, _) => Crash.Fire(DeleteSelectedPages());
        var rotCw = new MenuItem { Header = L.T("Rotate clockwise"), InputGesture = new KeyGesture(Key.R, KeyModifiers.Control) };
        rotCw.Click += (_, _) => Crash.Fire(RotateSelected(+1));
        var rotCcw = new MenuItem { Header = L.T("Rotate counter-clockwise"), InputGesture = new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift) };
        rotCcw.Click += (_, _) => Crash.Fire(RotateSelected(-1));
        var first = new MenuItem { Header = L.T("Move to start") };
        first.Click += (_, _) => Crash.Fire(MoveSelected(toStart: true));
        var last = new MenuItem { Header = L.T("Move to end") };
        last.Click += (_, _) => Crash.Fire(MoveSelected(toStart: false));
        var menu = new ContextMenu();
        menu.Items.Add(rotCw);
        menu.Items.Add(rotCcw);
        menu.Items.Add(new Separator());
        menu.Items.Add(del);
        menu.Items.Add(new Separator());
        menu.Items.Add(first);
        menu.Items.Add(last);
        return menu;
    }

    void ToggleSidebar()
    {
        if (_presenting) return;
        _sidebarVisible = !_sidebarVisible;
        _sidebar.IsVisible = _sidebarVisible;
        _btnSidebar.IsChecked = false;
    }

    void UpdateUi()
    {
        bool has = _s != null;
        _emptyState.IsVisible = !has;
        _canvas.IsVisible = has;
        _btnUndo.IsEnabled = has && _s!.CanUndo;
        _btnRedo.IsEnabled = has && _s!.CanRedo;
        _btnRotate.IsEnabled = has;
        _btnPrint.IsEnabled = has;
        foreach (var (t, b) in _toolBtns) { b.IsEnabled = has; b.IsChecked = has && _canvas.Tool == t; }
        _sketchBar.IsVisible = has && _presenting;
        UpdateSketchBar();
        _sketchPen.IsChecked = _canvas.Tool == Tool.Pen;
        _sketchText.IsChecked = _canvas.Tool == Tool.Text;
        Title = has ? $"{Path.GetFileName(_s!.Path)} – {AppName}" : AppName;
        var files = has ? FolderFiles(_s!.Path, maxAgeSeconds: 10) : [];
        int pos = has ? files.FindIndex(p => SamePath(p, _s!.Path)) : -1;
        _folderPos.Text = files.Count > 1 && pos >= 0 ? L.F("{0} of {1}", pos + 1, files.Count) : "";
        // The file name is in the title bar; the toolbar only has the way to the other files in the folder.
        _folderButton.IsVisible = _folderPos.Text.Length > 0;
        UpdateStatus();
    }

    void UpdateStatus()
    {
        if (_s == null)
        {
            _scaleText.Text = ""; _pageText.Text = ""; _infoText.Text = _flash ?? ""; _lockText.Text = ""; _lockGlyph.IsVisible = false;
            return;
        }
        int cur = _canvas.CurrentPage;
        _thumbs.Current = cur;
        int src = _s.Order.Count > 0 ? _s.Order[Math.Min(cur, _s.Order.Count - 1)] : 0;
        if (_s.Scales.TryGetValue(src, out var k))
        {
            _scaleText.Text = L.T("Scale ") + Fmt.Scale(k);
            _scaleText.Foreground = Pal.TextSecondary;
        }
        else
        {
            _scaleText.Text = L.T("Scale not set");
            _scaleText.Foreground = Pal.TextMuted;
        }
        _pageText.Text = L.F("Page {0} of {1}", cur + 1, _s.PageCount);
        _zoomText.Text = (_canvas.Zoom / (96.0 / 72.0) * 100).ToString("0", CultureInfo.InvariantCulture) + " %";

        _infoText.Text = _flash ?? _canvas.MeasurementInfo() ?? (_canvas.Tool switch
        {
            Tool.Length => L.T("Click to measure. Double-click or Enter finishes. Shift = straight line, Alt = no snapping."),
            Tool.Area => L.T("Click around the area. Double-click or Enter closes it. Shift = straight line, Alt = no snapping."),
            Tool.Calibrate => L.T("Measure along a dimension of known length: click at its start and at its end."),
            Tool.Pen => L.T("Draw with the mouse. Ctrl+Z removes the last stroke. Sketches are not saved to the file."),
            Tool.Text => _canvas.IsEditingText ? L.T("Type. Enter finishes, Shift+Enter starts a new line.") : L.T("Click where the text should go and type. Click a text to edit it. Not saved to the file."),
            _ => "",
        });
        _infoText.Foreground = _flash != null ? Pal.Accent : _canvas.MeasurementInfo() != null ? Pal.Text : Pal.TextMuted;

        if (_s.IsDirty)
        {
            // The changes are already saved. Offer to write the original back.
            _lockGlyph.IsVisible = true;
            SetLock(Icons.Undo, L.T("Restore original"), Pal.TextSecondary);
        }
        else
        {
            _lockGlyph.IsVisible = false;
            _lockText.Text = "";
        }
    }

    void SetLock(string icon, string text, IBrush brush)
    {
        var parent = _lockGlyph.Parent as StackPanel;
        if (parent != null && (string?)_lockGlyph.Tag != icon)
        {
            var g = new Glyph(icon, 14) { VerticalAlignment = VerticalAlignment.Center, Tag = icon };
            parent.Children[0] = g;
            _lockGlyph = g;
        }
        _lockGlyph.Foreground = brush;
        _lockText.Text = text;
        _lockText.Foreground = brush;
    }

    /// <summary>Diagnostics: set FUNKIS_LOG=<file> to log file events.</summary>
    static void Log(string text)
    {
        if (Environment.GetEnvironmentVariable("FUNKIS_LOG") is { Length: > 0 } f)
            try { File.AppendAllText(f, $"{DateTime.Now:HH:mm:ss.fff} {text}\n"); } catch { }
    }

    void Flash(string text)
    {
        Log("message: " + text);
        _flash = text;
        _flashTimer.Stop();
        _flashTimer.Start();
        UpdateStatus();
    }

    // =====================================================================
    // Open, reload, save
    // =====================================================================

    async Task OpenDialog()
    {
        var start = _s != null ? await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(_s.Path)!) : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            SuggestedStartLocation = start,
            Title = L.T("Open PDF"),
            FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] }],
        });
        foreach (var path in files.Select(f => f.TryGetLocalPath()).OfType<string>())
            OpenPath(path);
    }

    /// <summary>
    /// Files from a later launch (double-click in Explorer while the program is running).
    /// With no files: bring up an empty window, or open a new one.
    /// </summary>
    public static void OpenFromElsewhere(string[] paths)
    {
        Log("from another launch: " + (paths.Length == 0 ? "(no files)" : string.Join(" | ", paths)));
        Crash.Note("from another launch: " + (paths.Length == 0 ? "(no files)" : string.Join(" | ", paths.Select(Path.GetFileName))));
        var anchor = Windows.LastOrDefault(w => w.IsVisible);
        if (paths.Length == 0)
        {
            var empty = Windows.FirstOrDefault(w => w._s == null && !w._loading);
            if (empty != null) { BringToFront(empty); return; }
            if (anchor == null) { new MainWindow(null).Show(); return; }
            BringToFront(anchor.NewWindow(null));
            return;
        }
        foreach (var path in paths)
        {
            anchor = Windows.LastOrDefault(w => w.IsVisible);
            if (anchor == null) { new MainWindow(path).Show(); continue; }
            anchor.OpenPath(path);
        }
        var target = Windows.FirstOrDefault(w => w._s != null && SamePath(w._s.Path, paths[^1])) ?? Windows.LastOrDefault();
        if (target != null) BringToFront(target);
    }

    static void BringToFront(MainWindow w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    MainWindow NewWindow(string? path)
    {
        var w = new MainWindow(path)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = Width,
            Height = Height,
            Position = Position + new PixelPoint(32, 32),
        };
        if (WindowState == WindowState.Maximized) w.WindowState = WindowState.Maximized;
        w.Show();
        return w;
    }

    /// <summary>Opens a file: in this window if it is empty, otherwise in a new window (or shows the window where it is already open).</summary>
    void OpenPath(string path)
    {
        var existing = Windows.FirstOrDefault(w => w._s != null && SamePath(w._s.Path, path));
        if (existing != null) { BringToFront(existing); return; }
        var empty = _s == null && !_loading ? this : Windows.FirstOrDefault(w => w._s == null && !w._loading && w.IsVisible);
        if (empty != null) { Crash.Fire(empty.Load(path)); return; }
        NewWindow(path);
    }

    bool _loading;

    /// <summary>Loads a file into this window (replacing any current one). Returns false if it could not be opened.</summary>
    async Task<bool> Load(string path, bool quiet = false)
    {
        _loading = true;
        var name = Path.GetFileName(path);
        Crash.Note($"open {name}");
        try
        {
            var s = await Task.Run(() => DocumentSession.Open(path));
            Crash.Note($"opened {name}: {s.PageCount} pages, {s.Bytes.Length / 1024} kB");
            SetSession(s, keepView: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfException)
        {
            Crash.Note($"could not open {name}: {ex.GetType().Name}");
            if (quiet) Flash(L.F("Could not open {0}.", Path.GetFileName(path)));
            else await MessageDialog.Show(this, L.T("Could not open the file"), $"{Path.GetFileName(path)}\n\n{ex.Message}", ["OK"]);
            return false;
        }
        finally { _loading = false; }
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    List<string> FolderFiles(string path, double maxAgeSeconds)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (_folderCache is { } fc && fc.Dir == dir && (DateTime.Now - fc.Read).TotalSeconds < maxAgeSeconds) return fc.Files;
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir)
                .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Path.GetFileName(p), NaturalComparer.Instance)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { files = []; }
        _folderCache = (dir, files, DateTime.Now);
        return files;
    }

    /// <summary>Browse to the previous/next PDF in the same folder (in the same window, like a photo viewer).</summary>
    async Task Navigate(int delta)
    {
        if (_s == null || _loading) return;
        var files = FolderFiles(_s.Path, maxAgeSeconds: 0);
        if (files.Count <= 1) { Flash(L.T("There are no other PDF files in this folder.")); return; }
        int i = files.FindIndex(p => SamePath(p, _s.Path));
        if (i < 0) i = delta > 0 ? -1 : files.Count; // current file deleted: start from the edge
        for (int step = 1; step < files.Count + 1; step++)
        {
            var cand = files[((i + delta * step) % files.Count + files.Count) % files.Count];
            if (_s != null && SamePath(cand, _s.Path)) return;
            if (await Load(cand, quiet: true)) return;
        }
    }

    void SetSession(DocumentSession? s, bool keepView)
    {
        var old = _s;
        if (old != null) old.Changed -= OnSessionChanged;
        _s = s;
        if (s != null) s.Changed += OnSessionChanged;
        _rs.SetDocument(s?.Doc);
        _searchCts?.Cancel();
        _search = s != null ? new TextSearch(s.Doc) : null;
        _hits = []; _hitIdx = -1;
        _thumbs.SetSession(s);
        _canvas.SetSession(s, keepView);
        if (old != null && !ReferenceEquals(old, s)) old.Dispose();
        if (s != null && (old == null || old.Path != s.Path)) _thumbScroll.Offset = default;
        StartWatching(s?.Path);
        UpdateUi();
        if (_searchBar.IsVisible && s != null) RunSearch(reveal: false);
    }

    void OnSessionChanged()
    {
        if (_s != null && _s.LastRotated.Count > 0)
        {
            _rs.Invalidate();
            _canvas.PagesRotated(_s.LastRotated);
            _thumbs.PagesRotated(_s.LastRotated);
            _search?.Forget(_s.LastRotated);
        }
        if (_searchBar.IsVisible && _hits.Count > 0) RunSearch(reveal: false);
        UpdateUi();
    }

    /// <summary>Rotates the pages selected in the page panel (otherwise the page shown).</summary>
    async Task RotateSelected(int quarterTurns)
    {
        if (_s == null) return;
        var positions = _thumbs.Selected.Count > 0 ? _thumbs.Selected.ToList() : [_canvas.CurrentPage];
        var current = _canvas.CurrentPage;
        var s = _s;
        if (!await Edit(() => s.RotatePages(positions.Select(i => s.Order[i]), quarterTurns), _thumbs.Selected.Count > 0 ? positions : null, Pages(positions, "Page {0} rotated", "{0} pages rotated"))) return;
        if (positions.Contains(current)) _canvas.FitPage(current);
    }

    void StartWatching(string? path)
    {
        _watcher?.Dispose();
        _watcher = null;
        _pollTimer.Stop();
        _reloadAttempts = 0;
        if (path == null) return;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var w = new FileSystemWatcher(dir, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
            };
            void Ping(object? _, FileSystemEventArgs __) => Dispatcher.UIThread.Post(ScheduleReloadCheck);
            w.Changed += Ping;
            w.Created += Ping;
            w.Renamed += (o, e) => Ping(o, e);
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { /* t.ex. nätverksenhet utan stöd – pollningen nedan tar över */ }
        _stamp = Stamp(path);
        _pollTimer.Start();
    }

    static (DateTime, long) Stamp(string path)
    {
        try { var fi = new FileInfo(path); return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : (default, -1); }
        catch { return (default, -1); }
    }

    void PollFile()
    {
        if (_s == null) return;
        var st = Stamp(_s.Path);
        if (st != _stamp) ScheduleReloadCheck();
    }

    void ScheduleReloadCheck()
    {
        Log("change detected");
        _reloadTimer.Stop();
        _reloadTimer.Start();
    }

    async Task ReloadCheck()
    {
        var s = _s;
        if (s == null) return;
        _stamp = Stamp(s.Path);
        if (_stamp.Len < 0) { Flash(L.T("The file has been moved or deleted.")); return; }

        byte[] bytes;
        try { bytes = DocumentSession.ReadShared(s.Path); }
        catch (IOException) { RetryReload(); return; }
        catch (UnauthorizedAccessException) { return; }

        // What we last wrote ourselves (or the original) – nothing new.
        if (bytes.AsSpan().SequenceEqual(s.DiskBytes)) { _reloadAttempts = 0; return; }

        DocumentSession fresh;
        try { fresh = DocumentSession.FromBytes(s.Path, bytes); }
        catch (PdfException) { RetryReload(); return; } // probably not finished writing yet

        _reloadAttempts = 0;
        await Task.Run(() => fresh.PrepareInherit(s));
        if (!ReferenceEquals(_s, s)) { fresh.Dispose(); return; }
        int dropped = fresh.InheritFrom(s, s.IsDirty ? s.Order : null);
        SetSession(fresh, keepView: true);
        Flash(dropped > 0
            ? L.T("The file has changed – showing the latest version. Measurements and sketches on pages that changed were removed.")
            : L.T("The file has changed – showing the latest version."));
    }

    void RetryReload()
    {
        if (++_reloadAttempts > 20) { _reloadAttempts = 0; return; }
        _reloadTimer.Interval = TimeSpan.FromMilliseconds(500);
        ScheduleReloadCheck();
    }

    /// <summary>
    /// Makes a page edit. The session locks the file, checks it, writes and releases it at once.
    /// If that fails, nothing changes – neither the file nor what is shown.
    /// </summary>
    async Task<bool> Edit(Func<CommitResult> op, List<int>? selectPositions, string what, bool isUndo = false)
    {
        if (_s == null) return false;
        var s = _s;
        var result = op();
        Crash.Note($"edit \"{what}\": {result}");
        switch (result)
        {
            case CommitResult.Ok:
                _thumbs.OrderChanged(selectPositions);
                _canvas.OrderChanged();
                UpdateUi();
                if (isUndo) Toast(what + L.T(" · saved"), L.T("Redo"), () => Crash.Fire(Redo()));
                else Toast(what + L.T(" · saved"), L.T("Undo"), () => Crash.Fire(Undo()));
                return true;
            case CommitResult.CouldNotLock:
                await MessageDialog.Show(this, L.T("The file can’t be changed right now"),
                    L.T("The file is open in another program or is read-only. Nothing has been changed.\n\nClose it in the other program and try again, or save a copy (Ctrl+Shift+S)."),
                    ["OK"]);
                return false;
            case CommitResult.ChangedOnDisk:
                var r = await MessageDialog.Show(this, L.T("The file has changed"),
                    L.T("The file was changed on disk after it was opened here, so your change was not made. The latest version will now load – then make the change again."),
                    ["Ladda om", "Avbryt"]);
                if (r == 0) await ForceReload();
                return false;
            default:
                await MessageDialog.Show(this, L.T("Could not save"), (s.LastError ?? L.T("Unknown error.")) + L.T("\n\nNothing has been changed."), ["OK"]);
                UpdateUi();
                return false;
        }
    }

    async Task ForceReload()
    {
        if (_s == null) return;
        try
        {
            var s = _s;
            var fresh = DocumentSession.Open(s.Path);
            await Task.Run(() => fresh.PrepareInherit(s));
            if (!ReferenceEquals(_s, s)) { fresh.Dispose(); return; }
            int dropped = fresh.InheritFrom(s, s.IsDirty ? s.Order : null);
            SetSession(fresh, keepView: true);
            if (dropped > 0) Flash(L.T("Measurements and sketches on pages that changed were removed."));
        }
        catch (Exception ex) when (ex is IOException or PdfException or UnauthorizedAccessException)
        {
            await MessageDialog.Show(this, L.T("Could not reload"), ex.Message, ["OK"]);
        }
    }

    async Task<bool> SaveAs()
    {
        if (_s == null) return false;
        var start = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(_s.Path)!);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Save copy as"),
            SuggestedFileName = Path.GetFileNameWithoutExtension(_s.Path) + L.T(" (edited).pdf"),
            DefaultExtension = "pdf",
            SuggestedStartLocation = start,
            FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return false;
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_s.Path), StringComparison.OrdinalIgnoreCase))
        {
            Flash(L.T("Changes are already saved directly to the file."));
            return true;
        }
        try
        {
            var oldOrder = _s.Order.ToList();
            var bytes = _s.SaveAs(path);
            var fresh = DocumentSession.FromBytes(path, bytes);
            var s = _s;
            await Task.Run(() => fresh.PrepareInherit(s));
            fresh.InheritFrom(s, oldOrder);
            SetSession(fresh, keepView: true);
            Flash(L.F("Saved as {0}.", Path.GetFileName(path)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or PdfException or UnauthorizedAccessException)
        {
            await MessageDialog.Show(this, L.T("Could not save"), ex.Message, ["OK"]);
            return false;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Windows.Remove(this);
        _watcher?.Dispose();
        _rs.Dispose();
        _s?.Dispose();
    }

    // =====================================================================
    // Pages
    // =====================================================================

    async Task ChangeOrder(List<int> order, List<int> selectPositions, string what)
    {
        if (_s == null || order.SequenceEqual(_s.Order)) return;
        var s = _s;
        await Edit(() => s.SetOrder(order), selectPositions, what);
    }

    /// <summary>"Page 3 deleted" or "2 pages deleted" (positions count from 0).</summary>
    static string Pages(IEnumerable<int> positions, string one, string many)
    {
        var p = positions.Distinct().OrderBy(x => x).ToList();
        return p.Count == 1 ? L.F(one, p[0] + 1) : L.F(many, p.Count);
    }

    async Task DeleteSelectedPages()
    {
        if (_s == null) return;
        var sel = _thumbs.Selected.Count > 0 ? _thumbs.Selected.ToHashSet() : [_canvas.CurrentPage];
        if (sel.Count >= _s.PageCount)
        {
            await MessageDialog.Show(this, L.T("Can’t delete all pages"), L.T("A document must have at least one page."), ["OK"]);
            return;
        }
        var order = _s.Order.Where((_, i) => !sel.Contains(i)).ToList();
        var next = Math.Min(sel.Min(), order.Count - 1);
        await ChangeOrder(order, [next], Pages(sel, "Page {0} deleted", "{0} pages deleted"));
    }

    async Task MoveSelected(bool toStart)
    {
        if (_s == null || _thumbs.Selected.Count == 0) return;
        var sel = _thumbs.Selected.ToList();
        var moving = sel.Select(i => _s.Order[i]).ToList();
        var rest = _s.Order.Where((_, i) => !sel.Contains(i)).ToList();
        var order = toStart ? moving.Concat(rest).ToList() : rest.Concat(moving).ToList();
        var start = toStart ? 0 : rest.Count;
        await ChangeOrder(order, Enumerable.Range(start, moving.Count).ToList(), Pages(sel, "Page {0} moved", "{0} pages moved"));
    }

    async Task Undo()
    {
        if (_s == null) return;
        // With the pen or text tool selected, Ctrl+Z undoes the sketch, not page edits.
        if (_canvas.Tool is Tool.Pen or Tool.Text && _canvas.UndoSketch()) return;
        if (!_s.CanUndo) return;
        await Edit(_s.Undo, null, L.T("Undone"), isUndo: true);
    }

    async Task Redo()
    {
        if (_s == null || !_s.CanRedo) return;
        await Edit(_s.Redo, null, L.T("Redone"));
    }

    // =====================================================================
    // Tools, scale and calibration
    // =====================================================================

    async Task SelectTool(Tool tool)
    {
        Crash.Note($"tool {tool}");
        if (_s == null) return;
        if (tool == Tool.Calibrate)
        {
            int src = _s.Order[_canvas.CurrentPage];
            if (!_s.Scales.ContainsKey(src))
            {
                // First time: ask for the scale (prefilled). The dialog can lead on to calibration.
                await AskScale(src);
                return;
            }
            StartCalibrate();
            return;
        }
        _canvas.Tool = tool;
        UpdateUi();
    }

    void StartCalibrate()
    {
        if (_canvas.Tool != Tool.Calibrate) _toolBeforeCalibrate = _canvas.Tool == Tool.Pan ? Tool.Length : _canvas.Tool;
        _canvas.Tool = Tool.Calibrate;
        UpdateUi();
    }

    async Task<bool> EnsureScale(int src)
    {
        await AskScale(src);
        return _s != null && _s.Scales.ContainsKey(src);
    }

    async Task AskScale(int src, bool fromStatus = false)
    {
        var s = _s;
        if (s == null) return;
        var doc = s.Doc;
        var size = doc.PageSizes[src];

        // Guess the scale from the page's text (in the background – large drawings can have a lot of text).
        var cands = await Task.Run(() =>
        {
            var (text, xs, ys) = doc.GetPageText(src);
            return ScaleGuesser.Guess(text, xs, ys, size.Width, size.Height);
        });
        if (!ReferenceEquals(_s, s)) return;

        double n;
        string? reason;
        int vi = s.Order.IndexOf(src);
        if (s.Scales.TryGetValue(src, out var existing))
        {
            n = Fmt.ScaleN(existing); reason = L.T("Current scale");
        }
        else if (cands.Count > 0)
        {
            n = cands[0].N; reason = cands[0].Reason;
        }
        else if (NeighbourScale(s, vi) is (double k, int page))
        {
            n = Fmt.ScaleN(k); reason = L.F("Same as page {0}", page + 1);
        }
        else if (_lastUsedN > 0)
        {
            n = _lastUsedN; reason = L.T("Last used scale");
        }
        else
        {
            n = 100; reason = L.T("No scale found on the page – please check");
        }

        bool suggestAll = s.PageCount > 1 && s.Scales.Count == 0 && await AllPagesLookSame(s, cands.Count > 0 ? cands[0].N : null);
        if (!ReferenceEquals(_s, s)) return;

        var r = await ScaleDialog.Show(this, vi + 1, s.PageCount, cands, n, reason, suggestAll);
        if (!ReferenceEquals(_s, s)) return;
        switch (r.Action)
        {
            case ScaleDialogAction.Ok:
                var mmPerPt = r.N * ScaleGuesser.MmPerPoint;
                ApplyScale(s, src, mmPerPt, r.AllPages);
                _lastUsedN = r.N;
                if (!fromStatus && _canvas.Tool is Tool.Pan or Tool.Calibrate) { _canvas.Tool = Tool.Length; }
                UpdateUi();
                _canvas.InvalidateVisual();
                break;
            case ScaleDialogAction.Calibrate:
                StartCalibrate();
                Flash(L.T("Click at the start and at the end of a dimension of known length."));
                break;
        }
    }

    static (double, int)? NeighbourScale(DocumentSession s, int vi)
    {
        for (int d = 1; d < s.Order.Count; d++)
        {
            foreach (var j in new[] { vi - d, vi + d })
                if (j >= 0 && j < s.Order.Count && s.Scales.TryGetValue(s.Order[j], out var k)) return (k, j);
        }
        return null;
    }

    /// <summary>Suggest "all pages" if the other pages state the same scale (or none at all). Only for documents of manageable size.</summary>
    static async Task<bool> AllPagesLookSame(DocumentSession s, int? n)
    {
        if (s.PageCount > 40) return false;
        var doc = s.Doc;
        return await Task.Run(() =>
        {
            var formats = new HashSet<int?>();
            for (int i = 0; i < doc.PageCount; i++)
            {
                var sz = doc.PageSizes[i];
                formats.Add(ScaleGuesser.PageFormat(sz.Width, sz.Height));
                if (formats.Count > 1) return false;
                var (text, xs, ys) = doc.GetPageText(i);
                var c = ScaleGuesser.Guess(text, xs, ys, sz.Width, sz.Height);
                if (c.Count > 0 && n != null && c[0].N != n) return false;
                if (c.Count > 0 && n == null) return false;
            }
            return true;
        });
    }

    static void ApplyScale(DocumentSession s, int src, double mmPerPt, bool all)
    {
        if (all) for (int i = 0; i < s.Doc.PageCount; i++) s.Scales[i] = mmPerPt;
        else s.Scales[src] = mmPerPt;
    }

    async Task OnCalibrationMeasured(int src, double lengthPt)
    {
        var s = _s;
        if (s == null || lengthPt <= 0) return;
        string? guess = s.Scales.TryGetValue(src, out var k) ? Math.Round(lengthPt * k).ToString("0", CultureInfo.InvariantCulture) : null;
        var r = await CalibrateDialog.Show(this, s.PageCount, guess);
        if (!ReferenceEquals(_s, s)) return;
        if (r is (double mm, bool all))
        {
            var mmPerPt = mm / lengthPt;
            ApplyScale(s, src, mmPerPt, all);
            _lastUsedN = Fmt.ScaleN(mmPerPt);
            Flash(L.F("Scale is now {0}.", Fmt.Scale(mmPerPt)));
            _canvas.Tool = _toolBeforeCalibrate;
            _canvas.InvalidateVisual();
        }
        UpdateUi();
    }

    // =====================================================================
    // Keyboard and drag-and-drop
    // =====================================================================

    void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        // Ctrl+W / Ctrl+F4 close the window (also from the search box), as in browsers and Windows programs.
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.W or Key.F4) { e.Handled = true; Close(); return; }
        if (e.Source is TextBox) return;
        if (_canvas.IsEditingText)
        {
            // Letters arrive as text input; only the editing keys are handled here.
            if (_canvas.EditKey(e.Key, e.KeyModifiers)) { e.Handled = true; UpdateStatus(); }
            return;
        }
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
        {
            _canvas.ModifiersChanged(e.KeyModifiers);
            e.Handled = e.Key is Key.LeftAlt or Key.RightAlt; // stop Alt from moving the focus
            return;
        }
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool handled = true;

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.O: Crash.Fire(OpenDialog()); break;
                case Key.P: Crash.Fire(Print()); break;
                case Key.F: OpenSearch(); break;
                case Key.C when !shift: Crash.Fire(CopyImage()); break;
                case Key.S when shift: Crash.Fire(SaveAs()); break;
                case Key.S: Flash(L.T("Page changes are saved directly to the file. Ctrl+Shift+S saves a copy.")); break;
                case Key.Z when shift: Crash.Fire(Redo()); break;
                case Key.Z: Crash.Fire(Undo()); break;
                case Key.Y: Crash.Fire(Redo()); break;
                case Key.B: ToggleSidebar(); break;
                case Key.R when shift: Crash.Fire(RotateSelected(-1)); break;
                case Key.R: Crash.Fire(RotateSelected(+1)); break;
                case Key.L: TogglePresentation(); break; // as in Acrobat
                case Key.D0 or Key.NumPad0: _canvas.FitPage(); break;
                case Key.D1 or Key.NumPad1: _canvas.SetZoom(96.0 / 72.0); break;
                case Key.D2 or Key.NumPad2: _canvas.FitWidth(); break;
                case Key.OemPlus or Key.Add: _canvas.ZoomBy(1.25); break;
                case Key.OemMinus or Key.Subtract: _canvas.ZoomBy(1 / 1.25); break;
                case Key.A when _thumbs.IsFocused: _thumbs.SelectAll(); break;
                default: handled = false; break;
            }
            e.Handled = handled;
            return;
        }

        if (e.Key == Key.F1) { Crash.Fire(ShowAbout()); e.Handled = true; return; }
        if (_s == null) return;
        if (e.Key == Key.F11) { TogglePresentation(); e.Handled = true; return; }
        if (_presenting)
        {
            switch (e.Key)
            {
                case Key.Escape when _canvas.Tool != Tool.Pan: Crash.Fire(SelectTool(Tool.Pan)); break;
                case Key.Escape: TogglePresentation(); break;
                case Key.P: Crash.Fire(SelectTool(Tool.Pen)); break;
                case Key.T: Crash.Fire(SelectTool(Tool.Text)); break;
                case Key.V or Key.H: Crash.Fire(SelectTool(Tool.Pan)); break;
                case Key.Delete when _canvas.Selected != null: _canvas.DeleteSelected(); break;
                case Key.Right or Key.Down or Key.PageDown or Key.Space or Key.Enter: PresentPage(+1); break;
                case Key.Left or Key.Up or Key.PageUp or Key.Back: PresentPage(-1); break;
                case Key.Home: _canvas.FitPage(0); break;
                case Key.End: _canvas.FitPage(_s.PageCount - 1); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Space: _canvas.SpaceDown = true; break;
            case Key.F3: SearchStep(shift ? -1 : 1); break;
            case Key.Escape:
                if (!_canvas.CancelDraft())
                {
                    if (_canvas.Selected != null) _canvas.ClearSelection();
                    else if (_searchBar.IsVisible) CloseSearch();
                    else { _canvas.Tool = Tool.Pan; UpdateUi(); }
                }
                break;
            case Key.Enter: _canvas.FinishDraft(); break;
            case Key.Delete or Key.Back:
                if (_canvas.Draft != null) break;
                if (_thumbs.IsFocused) Crash.Fire(DeleteSelectedPages());
                else if (!_canvas.DeleteSelected()) Flash(L.T("To delete, select a measurement or sketch (with the hand tool), or pages in the page panel."));
                break;
            case Key.V or Key.H: Crash.Fire(SelectTool(Tool.Pan)); break;
            case Key.L or Key.M: Crash.Fire(SelectTool(Tool.Length)); break;
            case Key.A: Crash.Fire(SelectTool(Tool.Area)); break;
            case Key.K: Crash.Fire(SelectTool(Tool.Calibrate)); break;
            case Key.P: Crash.Fire(SelectTool(Tool.Pen)); break;
            case Key.T: Crash.Fire(SelectTool(Tool.Text)); break;
            case Key.OemPlus or Key.Add: _canvas.ZoomBy(1.25); break;
            case Key.OemMinus or Key.Subtract: _canvas.ZoomBy(1 / 1.25); break;
            case Key.PageDown: _canvas.ScrollToPage(Math.Min(_s.PageCount - 1, _canvas.CurrentPage + 1)); break;
            case Key.PageUp: _canvas.ScrollToPage(Math.Max(0, _canvas.CurrentPage - 1)); break;
            case Key.Home: _canvas.ScrollToPage(0); break;
            case Key.End: _canvas.ScrollToPage(_s.PageCount - 1); break;
            case Key.Left: Crash.Fire(Navigate(-1)); break;
            case Key.Right: Crash.Fire(Navigate(+1)); break;
            case Key.Down when !_thumbs.IsFocused: _canvas.ScrollBy(0, 60); break;
            case Key.Up when !_thumbs.IsFocused: _canvas.ScrollBy(0, -60); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = PdfPathFrom(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        foreach (var path in PdfPathsFrom(e)) OpenPath(path);
    }

    static string? PdfPathFrom(DragEventArgs e) => PdfPathsFrom(e).FirstOrDefault();

    static IEnumerable<string> PdfPathsFrom(DragEventArgs e) =>
        (e.DataTransfer.TryGetFiles() ?? [])
            .Select(f => f.TryGetLocalPath())
            .OfType<string>()
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .ToList();
}
