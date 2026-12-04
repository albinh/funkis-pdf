using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FunkisPdf.Pdf;

namespace FunkisPdf.UI;

static class DialogKit
{
    public static Window Make(string title, Control content, double width = 400)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Pal.Chrome,
            Content = new Border { Padding = new Thickness(22, 18, 22, 18), Child = content },
        };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        return w;
    }

    public static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Pal.Text, Margin = new Thickness(0, 0, 0, 4),
    };

    public static TextBlock Body(string text, IBrush? brush = null, double size = 13) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Pal.TextSecondary, TextWrapping = TextWrapping.Wrap,
    };

    public static Button Btn(string text, bool primary = false)
    {
        var b = new Button { Content = text, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(14, 6) };
        if (primary) b.Classes.Add("accent");
        return b;
    }

    public static StackPanel ButtonRow(params Button[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    public static Button Link(string text)
    {
        var b = new Button
        {
            Content = text, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Foreground = Pal.Accent, Cursor = new Cursor(StandardCursorType.Hand), FontSize = 13,
        };
        return b;
    }
}

public enum ScaleDialogAction { Cancel, Ok, Calibrate }

public sealed record ScaleDialogResult(ScaleDialogAction Action, double N = 0, bool AllPages = false);

/// <summary>Asks for the scale, prefilled with the best guess.</summary>
public static class ScaleDialog
{
    public static async Task<ScaleDialogResult> Show(Window owner, int pageNumber, int pageCount, List<ScaleCandidate> candidates,
        double suggestedN, string? suggestionReason, bool suggestAllPages)
    {
        var result = new ScaleDialogResult(ScaleDialogAction.Cancel);
        var box = new TextBox { Text = suggestedN.ToString("0.##", CultureInfo.InvariantCulture), Width = 110, FontSize = 15 };
        var prefix = new TextBlock { Text = "1 :", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Foreground = Pal.Text };
        var error = DialogKit.Body("", Pal.Warning, 12);
        error.IsVisible = false;

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(DialogKit.Heading(L.T("Set scale")));
        root.Children.Add(DialogKit.Body(pageCount > 1 ? L.F("The page has no scale (page {0} of {1}).", pageNumber, pageCount) : L.T("The page has no scale.")));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(prefix);
        row.Children.Add(box);
        root.Children.Add(row);
        if (suggestionReason != null)
            root.Children.Add(DialogKit.Body(suggestionReason, Pal.TextMuted, 12));

        var others = candidates.Select(c => c.N).Distinct().Take(6).ToList();
        if (others.Count > 1)
        {
            var chips = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            chips.Children.Add(new TextBlock { Text = L.T("Found on the page:"), FontSize = 12, Foreground = Pal.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            foreach (var n in others)
            {
                var chip = new Button { Content = $"1:{n}", FontSize = 12, Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 0) };
                chip.Click += (_, _) => { box.Text = n.ToString(CultureInfo.InvariantCulture); box.Focus(); box.SelectAll(); };
                chips.Children.Add(chip);
            }
            root.Children.Add(chips);
        }

        var all = new CheckBox { Content = L.T("Use for all pages"), IsChecked = suggestAllPages, IsVisible = pageCount > 1, FontSize = 13 };
        root.Children.Add(all);

        var calib = DialogKit.Link(L.T("Calibrate against a known dimension instead"));
        root.Children.Add(calib);
        root.Children.Add(error);

        var cancel = DialogKit.Btn(L.T("Cancel"));
        var ok = DialogKit.Btn("OK", primary: true);
        ok.IsDefault = true;
        root.Children.Add(DialogKit.ButtonRow(cancel, ok));

        var w = DialogKit.Make(L.T("Scale"), root);
        cancel.Click += (_, _) => w.Close();
        calib.Click += (_, _) => { result = new ScaleDialogResult(ScaleDialogAction.Calibrate); w.Close(); };
        ok.Click += (_, _) =>
        {
            var t = (box.Text ?? "").Trim().Replace(',', '.');
            if (t.StartsWith("1:")) t = t[2..].Trim();
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n <= 0 || n > 100000)
            {
                error.Text = L.T("Enter a scale, e.g. 100 for 1:100.");
                error.IsVisible = true;
                return;
            }
            result = new ScaleDialogResult(ScaleDialogAction.Ok, n, all.IsChecked == true);
            w.Close();
        };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }
}

public static class CalibrateDialog
{
    /// <summary>Returns (known length in mm, all pages) or null.</summary>
    public static async Task<(double Mm, bool AllPages)?> Show(Window owner, int pageCount, string? currentGuessMm)
    {
        (double, bool)? result = null;
        var box = new TextBox { Text = currentGuessMm ?? "", Width = 140, FontSize = 15, PlaceholderText = "5000" };
        var error = DialogKit.Body("", Pal.Warning, 12);
        error.IsVisible = false;

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(DialogKit.Heading(L.T("Calibrate")));
        root.Children.Add(DialogKit.Body(L.T("What is the real length of the line you drew?")));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(box);
        row.Children.Add(new TextBlock { Text = "mm", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Foreground = Pal.Text });
        root.Children.Add(row);
        var all = new CheckBox { Content = L.T("Use for all pages"), IsVisible = pageCount > 1, FontSize = 13 };
        root.Children.Add(all);
        root.Children.Add(error);
        var cancel = DialogKit.Btn(L.T("Cancel"));
        var ok = DialogKit.Btn("OK", primary: true);
        ok.IsDefault = true;
        root.Children.Add(DialogKit.ButtonRow(cancel, ok));

        var w = DialogKit.Make(L.T("Calibrate"), root, 360);
        cancel.Click += (_, _) => w.Close();
        ok.Click += (_, _) =>
        {
            var t = (box.Text ?? "").Replace(" ", "").Replace(" ", "");
            // Where "." is the decimal point (English), "," separates thousands: 1,250 = 1250.
            t = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == "." ? t.Replace(",", "") : t.Replace(',', '.');
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var mm) || mm <= 0)
            {
                error.Text = L.T("Enter the length in millimetres.");
                error.IsVisible = true;
                return;
            }
            result = (mm, all.IsChecked == true);
            w.Close();
        };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }
}

public static class MessageDialog
{
    /// <summary>Shows a question. Returns the index of the chosen button, or -1 if the window was closed.</summary>
    public static async Task<int> Show(Window owner, string title, string text, string[] buttons, int defaultIndex = 0)
    {
        int result = -1;
        var root = new StackPanel { Spacing = 8 };
        root.Children.Add(DialogKit.Heading(title));
        root.Children.Add(DialogKit.Body(text));
        var w = DialogKit.Make(title, root, 420);
        var btns = buttons.Select((b, i) =>
        {
            var btn = DialogKit.Btn(b, i == defaultIndex);
            btn.IsDefault = i == defaultIndex;
            btn.Click += (_, _) => { result = i; w.Close(); };
            return btn;
        }).ToArray();
        root.Children.Add(DialogKit.ButtonRow(btns));
        await w.ShowDialog(owner);
        return result;
    }
}

/// <summary>
/// Before the Windows print dialog: print at 100 % (keeps the drawing's scale) or fit to the paper.
/// The paper itself is chosen in the Windows dialog that follows.
/// </summary>
public static class PrintOptionsDialog
{
    static PrintScaling? _last; // remembered while the program runs

    public static async Task<PrintScaling?> Show(Window owner, Size pageSize)
    {
        PrintScaling? result = null;
        double wMm = pageSize.Width * 25.4 / 72, hMm = pageSize.Height * 25.4 / 72;
        // A page up to A3 most likely goes on paper of its own size; a bigger one most likely doesn't.
        bool upToA3 = Math.Max(wMm, hMm) <= 420 * 1.01 && Math.Min(wMm, hMm) <= 297 * 1.01;
        var initial = _last ?? (upToA3 ? PrintScaling.ActualSize : PrintScaling.Fit);

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(DialogKit.Heading(L.T("Print")));
        root.Children.Add(DialogKit.Body(L.F("The page is {0}. You choose the printer and paper in the next step.", PaperName(wMm, hMm))));

        RadioButton Option(string title, string sub, bool on)
        {
            var p = new StackPanel { Spacing = 2 };
            p.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Pal.Text });
            p.Children.Add(DialogKit.Body(sub, Pal.TextSecondary, 12));
            return new RadioButton { GroupName = "scaling", Content = p, IsChecked = on, Margin = new Thickness(0, 4, 0, 0) };
        }
        var actual = Option(L.T("Actual size (100 %)"),
            L.T("The drawing keeps its scale. If the page is larger than the paper, the edges are cut off."), initial == PrintScaling.ActualSize);
        var fit = Option(L.T("Fit to paper"),
            L.T("The whole page fits on the paper, but the scale no longer holds – 1:100 on A1 becomes about 1:200 on A3."), initial == PrintScaling.Fit);
        root.Children.Add(actual);
        root.Children.Add(fit);

        var cancel = DialogKit.Btn(L.T("Cancel"));
        var ok = DialogKit.Btn(L.T("Continue…"), primary: true);
        ok.IsDefault = true;
        root.Children.Add(DialogKit.ButtonRow(cancel, ok));

        var w = DialogKit.Make(L.T("Print"), root, 440);
        cancel.Click += (_, _) => w.Close();
        ok.Click += (_, _) =>
        {
            result = _last = fit.IsChecked == true ? PrintScaling.Fit : PrintScaling.ActualSize;
            w.Close();
        };
        w.Opened += (_, _) => ok.Focus();
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>"A1 (841 × 594 mm)" for ISO A sizes, otherwise just the size in millimetres.</summary>
    public static string PaperName(double wMm, double hMm)
    {
        var size = $"{wMm:0} × {hMm:0} mm";
        (string Name, double Short, double Long)[] iso = [("A0", 841, 1189), ("A1", 594, 841), ("A2", 420, 594), ("A3", 297, 420), ("A4", 210, 297), ("A5", 148, 210)];
        double s = Math.Min(wMm, hMm), l = Math.Max(wMm, hMm);
        foreach (var a in iso)
            if (Math.Abs(s - a.Short) <= 3 && Math.Abs(l - a.Long) <= 3) return $"{a.Name} ({size})";
        return size;
    }
}
