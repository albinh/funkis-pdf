using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace FunkisPdf.UI;

/// <summary>The app's colours. Follows the system's light/dark mode.</summary>
public static class Pal
{
    public static bool Dark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    static IBrush B(string light, string dark) => new SolidColorBrush(Color.Parse(Dark ? dark : light));

    public static IBrush Chrome => B("#FFFFFF", "#202020");
    public static IBrush Sidebar => B("#F7F7F5", "#1B1B1B");
    public static IBrush Canvas => B("#E6E5E1", "#121212");
    public static IBrush Line => B("#1F000000", "#26FFFFFF");
    public static IBrush Text => B("#1F1F1E", "#EDEDED");
    public static IBrush TextSecondary => B("#5F5E5A", "#A8A8A8");
    public static IBrush TextMuted => B("#8F8E8A", "#7A7A7A");
    public static IBrush Accent => B("#2F6FD6", "#6AA5F5");
    public static IBrush AccentBg => B("#E3EDFB", "#26374F");
    public static IBrush Hover => B("#EFEEEA", "#2C2C2C");
    public static IBrush Success => B("#2E7D4F", "#6CC08B");
    public static IBrush Warning => B("#9A6300", "#E0B050");
    public static IBrush PageShadow => B("#22000000", "#60000000");

    // Measurement colours are the same in both modes since they are drawn on the white page.
    public static readonly Color LengthColor = Color.Parse("#D85A30");
    public static readonly Color SketchColor = Color.Parse("#E0301E");
    public static readonly Color LengthLabel = Color.Parse("#993C1D");
    public static readonly Color AreaColor = Color.Parse("#378ADD");
    public static readonly Color AreaLabel = Color.Parse("#185FA5");
    public static readonly Color CalibColor = Color.Parse("#7F3FBF");
}

/// <summary>Simple line icons (24×24, drawn with strokes).</summary>
public static class Icons
{
    public const string Sidebar = "M3 4h18v16H3Z M9 4v16";
    public const string Open = "M3 6.5V19h16l2-8H7.5L5 19 M3 6.5V5h6l2 2h7v4";
    public const string Save = "M5 3h11l4 4v14H4V3Z M8 3v5h7V3 M7 21v-7h10v7";
    public const string Undo = "M9 14 4 9l5-5 M4 9h10.5a5.5 5.5 0 0 1 0 11H11";
    public const string Redo = "M15 14l5-5-5-5 M20 9H9.5a5.5 5.5 0 0 0 0 11H13";
    public const string Pan = "M12 2v20 M15 19l-3 3-3-3 M19 9l3 3-3 3 M2 12h20 M5 9l-3 3 3 3 M9 5l3-3 3 3";
    public const string Length = "M21.3 15.3a2.4 2.4 0 0 1 0 3.4l-2.6 2.6a2.4 2.4 0 0 1-3.4 0L2.7 8.7a2.4 2.4 0 0 1 0-3.4l2.6-2.6a2.4 2.4 0 0 1 3.4 0Z M14.5 12.5l2-2 M11.5 9.5l2-2 M8.5 6.5l2-2 M17.5 15.5l2-2";
    public const string Area = "M4 7l8-4 8 5-2 12H6Z";
    public const string Calibrate = "M3 12h18 M3 7v10 M21 7v10 M7 9.5 3.5 12 7 14.5 M17 9.5l3.5 2.5-3.5 2.5";
    public const string ZoomOut = "M5 12h14";
    public const string ZoomIn = "M12 5v14 M5 12h14";
    public const string Fit = "M3 8V3h5 M21 8V3h-5 M3 16v5h5 M21 16v5h-5";
    public const string FitWidth = "M3 4v16 M21 4v16 M7 12h10 M10 9l-3 3 3 3 M14 9l3 3-3 3";
    public const string Trash = "M3 6h18 M8 6V4h8v2 M6 6l1 15h10l1-15";
    public const string Lock = "M5 11h14v10H5Z M8 11V7a4 4 0 0 1 8 0v4";
    public const string LockOpen = "M5 11h14v10H5Z M8 11V7a4 4 0 0 1 7.9-1";
    public const string File = "M14 3H6v18h12V7Z M14 3v4h4";
    public const string Present = "M3 4h18v12H3Z M12 16v4 M8 20h8";
    public const string RotateCw = "M20 12a8 8 0 1 1-2.6-5.9L20 8.5 M20 3.5v5h-5";
    public const string Pen = "M17 3a2.85 2.85 0 0 1 4 4L7.5 20.5 2 22l1.5-5.5Z M15 5l4 4";
    public const string Text = "M4 7V4h16v3 M9 20h6 M12 4v16";
    public const string Close = "M6 6l12 12 M18 6 6 18";
    public const string Up = "M6 15l6-6 6 6";
    public const string Down = "M6 9l6 6 6-6";
    public const string Print = "M6 9V3h12v6 M6 18H3V9h18v9h-3 M6 14h12v7H6Z";
    public const string Camera = "M3 8h4l2-3h6l2 3h4v12H3Z M12 10.5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7Z";
    public const string Search = "M10.5 4a6.5 6.5 0 1 0 0 13 6.5 6.5 0 0 0 0-13Z M15.5 15.5 20 20";
    public const string Prev = "M15 6l-6 6 6 6";
    public const string Next = "M9 6l6 6-6 6";
}

public sealed class Glyph : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Glyph, IBrush?>(nameof(Foreground));

    static Glyph() => AffectsRender<Glyph>(ForegroundProperty);

    readonly Geometry _geo;

    public Glyph(string path, double size = 18)
    {
        _geo = Geometry.Parse(path);
        Width = Height = size;
        IsHitTestVisible = false;
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var s = Bounds.Width / 24.0;
        using (ctx.PushTransform(Matrix.CreateScale(s, s)))
            ctx.DrawGeometry(null, new Pen(Foreground ?? Pal.TextSecondary, 1.7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), _geo);
    }
}

/// <summary>Flat icon button for the toolbar.</summary>
public sealed class ToolButton : Border
{
    readonly Glyph _glyph;
    bool _hover, _pressed, _checked;

    public event Action? Click;

    public ToolButton(string icon, string tip, double size = 32)
    {
        _glyph = new Glyph(icon) { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Child = _glyph;
        Width = Height = size;
        CornerRadius = new CornerRadius(6);
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, tip);
        Refresh();
    }

    public bool IsChecked { get => _checked; set { _checked = value; Refresh(); } }

    public void Refresh()
    {
        Background = _checked ? Pal.AccentBg : _pressed ? Pal.Line : _hover ? Pal.Hover : Brushes.Transparent;
        _glyph.Foreground = _checked ? Pal.Accent : IsEnabled ? Pal.TextSecondary : Pal.TextMuted;
        Opacity = IsEnabled ? 1 : 0.45;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEffectivelyEnabledProperty || change.Property == IsEnabledProperty) Refresh();
    }

    protected override void OnPointerEntered(PointerEventArgs e) { _hover = true; Refresh(); }
    protected override void OnPointerExited(PointerEventArgs e) { _hover = false; _pressed = false; Refresh(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        Refresh();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);
        Refresh();
        var p = e.GetPosition(this);
        if (IsEnabled && new Rect(Bounds.Size).Contains(p)) Click?.Invoke();
        e.Handled = true;
    }
}
