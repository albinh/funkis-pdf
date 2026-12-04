using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FunkisPdf.Pdf;

/// <summary>How pages are sized on the paper.</summary>
public enum PrintScaling
{
    /// <summary>100 %, centred on the paper: the drawing keeps its scale. A page larger than the paper is cut at the edges.</summary>
    ActualSize,
    /// <summary>100 % for pages that fit on the paper; larger pages are shrunk to the printer's printable area.</summary>
    ShrinkLarge,
}

/// <summary>Pages printed, and the smallest and largest size they were printed at (1 = 100 %).</summary>
public sealed record PrintResult(int Pages, double MinScale, double MaxScale);

/// <summary>
/// Printing on Windows: the standard Windows print dialog, then each page drawn with PDFium in strips and
/// sent to the printer as bitmaps at up to 600 dpi. Portrait/landscape is chosen per page.
/// </summary>
public static unsafe partial class Printing
{
    public sealed class Job : IDisposable
    {
        public IntPtr Dc;
        public IntPtr DevMode;   // HGLOBAL with a DEVMODEW (may be zero)
        public IntPtr DevNames;  // HGLOBAL with a DEVNAMES (may be zero)
        public string PrinterName = "";
        /// <summary>The pages to print: positions 0-based in the document as shown.</summary>
        public List<int> Pages = [];

        public void Dispose()
        {
            if (Dc != IntPtr.Zero) { DeleteDC(Dc); Dc = IntPtr.Zero; }
            if (DevMode != IntPtr.Zero) { GlobalFree(DevMode); DevMode = IntPtr.Zero; }
            if (DevNames != IntPtr.Zero) { GlobalFree(DevNames); DevNames = IntPtr.Zero; }
        }
    }

    /// <summary>Shows the Windows print dialog. Null if cancelled.</summary>
    public static Job? ShowDialog(IntPtr owner, int pageCount, int currentPage)
    {
        const int MaxRanges = 32;
        var ranges = (PRINTPAGERANGE*)NativeMemory.AllocZeroed((nuint)(MaxRanges * sizeof(PRINTPAGERANGE)));
        try
        {
            var pd = new PRINTDLGEX
            {
                lStructSize = (uint)sizeof(PRINTDLGEX),
                hwndOwner = owner,
                Flags = PD_RETURNDC | PD_NOSELECTION | PD_USEDEVMODECOPIESANDCOLLATE,
                nMaxPageRanges = MaxRanges,
                lpPageRanges = (IntPtr)ranges,
                nMinPage = 1,
                nMaxPage = (uint)pageCount,
                nCopies = 1,
                nStartPage = START_PAGE_GENERAL,
            };
            int hr = PrintDlgExW(&pd);
            if (hr != 0) throw new Win32Exception(hr);
            var job = new Job { Dc = pd.hDC, DevMode = pd.hDevMode, DevNames = pd.hDevNames };
            if (pd.dwResultAction != PD_RESULT_PRINT) { job.Dispose(); return null; }
            if (job.Dc == IntPtr.Zero) { job.Dispose(); throw new InvalidOperationException(L.T("The printer could not be opened.")); }

            if ((pd.Flags & PD_CURRENTPAGE) != 0) job.Pages.Add(Math.Clamp(currentPage, 0, pageCount - 1));
            else if ((pd.Flags & PD_PAGENUMS) != 0)
            {
                for (int i = 0; i < pd.nPageRanges; i++)
                    for (uint p = ranges[i].nFromPage; p <= ranges[i].nToPage; p++)
                        if (p >= 1 && p <= pageCount) job.Pages.Add((int)p - 1);
            }
            else job.Pages.AddRange(Enumerable.Range(0, pageCount));

            if (job.DevNames != IntPtr.Zero)
            {
                var dn = (ushort*)GlobalLock(job.DevNames);
                if (dn != null)
                {
                    job.PrinterName = new string((char*)dn + dn[1]);
                    GlobalUnlock(job.DevNames);
                }
            }
            return job;
        }
        finally { NativeMemory.Free(ranges); }
    }

    /// <summary>The chosen paper, short and long side in millimetres (from the printer's device context).</summary>
    public static (double Short, double Long) PaperSizeMm(Job job)
    {
        double dpiX = GetDeviceCaps(job.Dc, LOGPIXELSX), dpiY = GetDeviceCaps(job.Dc, LOGPIXELSY);
        double w = GetDeviceCaps(job.Dc, PHYSICALWIDTH), h = GetDeviceCaps(job.Dc, PHYSICALHEIGHT);
        if (w <= 0 || h <= 0) { w = GetDeviceCaps(job.Dc, HORZRES); h = GetDeviceCaps(job.Dc, VERTRES); }
        if (dpiX <= 0 || dpiY <= 0) return (0, 0);
        double a = w / dpiX * 25.4, b = h / dpiY * 25.4;
        return (Math.Min(a, b), Math.Max(a, b));
    }

    /// <summary>Does a page of this size (points) fit on the paper, turned whichever way is best (1 % slack)?</summary>
    public static bool Fits(Avalonia.Size page, (double Short, double Long) paperMm)
    {
        double a = page.Width * 25.4 / 72, b = page.Height * 25.4 / 72;
        return Math.Min(a, b) <= paperMm.Short * 1.01 && Math.Max(a, b) <= paperMm.Long * 1.01;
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

    /// <summary>A job for a printer by name with its default settings, without a dialog (used by the tests).</summary>
    public static Job? ForPrinter(string name, IEnumerable<int> pages)
    {
        if (OpenPrinterW(name, out var hp, IntPtr.Zero) == 0) return null;
        var job = new Job { PrinterName = name, Pages = pages.ToList() };
        try
        {
            int size = DocumentPropertiesW(IntPtr.Zero, hp, name, IntPtr.Zero, IntPtr.Zero, 0);
            if (size > 0)
            {
                job.DevMode = GlobalAlloc(GMEM_MOVEABLE, (nuint)size);
                var dm = GlobalLock(job.DevMode);
                if (DocumentPropertiesW(IntPtr.Zero, hp, name, dm, IntPtr.Zero, DM_OUT_BUFFER) < 0) { GlobalUnlock(job.DevMode); GlobalFree(job.DevMode); job.DevMode = IntPtr.Zero; }
                else
                {
                    job.Dc = CreateDCW("WINSPOOL", name, null, dm);
                    GlobalUnlock(job.DevMode);
                }
            }
            if (job.Dc == IntPtr.Zero) job.Dc = CreateDCW("WINSPOOL", name, null, IntPtr.Zero);
        }
        finally { ClosePrinter(hp); }
        if (job.Dc == IntPtr.Zero) { job.Dispose(); return null; }
        return job;
    }

    /// <summary>
    /// Prints <paramref name="job"/>'s pages of <paramref name="doc"/>. <paramref name="outputFile"/> sends the
    /// job to a file instead (for "Microsoft Print to PDF" in the tests). Throws on failure. Returns the page count.
    /// </summary>
    public static PrintResult Print(Job job, PdfDoc doc, string title, PrintScaling scaling, string? outputFile = null, CancellationToken ct = default)
    {
        var hdc = job.Dc;
        fixed (char* t = title)
        fixed (char* o = outputFile)
        {
            var di = new DOCINFOW { cbSize = sizeof(DOCINFOW), lpszDocName = (IntPtr)t, lpszOutput = outputFile == null ? IntPtr.Zero : (IntPtr)o };
            if (StartDocW(hdc, &di) <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        int printed = 0;
        double min = double.MaxValue, max = 0;
        try
        {
            foreach (var page in job.Pages)
            {
                ct.ThrowIfCancellationRequested();
                if (page < 0 || page >= doc.PageCount) continue;
                var size = doc.PageSizes[page];
                SetOrientation(job, size.Width > size.Height);
                if (StartPage(hdc) <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                double s = PrintPage(hdc, doc, page, scaling);
                min = Math.Min(min, s); max = Math.Max(max, s);
                if (EndPage(hdc) <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                printed++;
            }
            if (EndDoc(hdc) <= 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        catch
        {
            AbortDoc(hdc);
            throw;
        }
        return new PrintResult(printed, printed > 0 ? min : 1, printed > 0 ? max : 1);
    }

    /// <summary>Turns the paper to match the page (between pages, via ResetDC). Drivers that can't simply ignore it.</summary>
    static void SetOrientation(Job job, bool landscape)
    {
        if (job.DevMode == IntPtr.Zero) return;
        var dm = (byte*)GlobalLock(job.DevMode);
        if (dm == null) return;
        try
        {
            *(uint*)(dm + 72) |= DM_ORIENTATION;               // dmFields
            *(short*)(dm + 76) = landscape ? (short)2 : (short)1; // dmOrientation: 1 portrait, 2 landscape
            ResetDCW(job.Dc, (IntPtr)dm);
        }
        finally { GlobalUnlock(job.DevMode); }
    }

    /// <summary>Prints one page; returns the size it was printed at (1 = 100 %).</summary>
    static double PrintPage(IntPtr hdc, PdfDoc doc, int page, PrintScaling scaling)
    {
        double dpiX = GetDeviceCaps(hdc, LOGPIXELSX), dpiY = GetDeviceCaps(hdc, LOGPIXELSY);
        double physW = GetDeviceCaps(hdc, PHYSICALWIDTH), physH = GetDeviceCaps(hdc, PHYSICALHEIGHT);
        double offX = GetDeviceCaps(hdc, PHYSICALOFFSETX), offY = GetDeviceCaps(hdc, PHYSICALOFFSETY);
        double printW = GetDeviceCaps(hdc, HORZRES), printH = GetDeviceCaps(hdc, VERTRES);
        if (dpiX <= 0 || dpiY <= 0 || printW <= 0 || printH <= 0) throw new InvalidOperationException(L.T("The printer reported no paper size."));
        if (physW <= 0 || physH <= 0) { physW = printW; physH = printH; offX = offY = 0; }

        var size = doc.PageSizes[page];
        double pageW = size.Width, pageH = size.Height;                // points

        // Fits on the sheet (1 % slack for rounding in paper sizes)?
        bool fits = pageW <= physW / dpiX * 72 * 1.01 && pageH <= physH / dpiY * 72 * 1.01;
        double s, x, y; // x, y: top left in device pixels (relative to the printable area)
        if (scaling == PrintScaling.ActualSize || fits)
        {
            // Centred on the sheet itself, not the printable area, so an A3 page on A3 lines up with the paper.
            s = 1;
            x = (physW - pageW * dpiX / 72) / 2 - offX;
            y = (physH - pageH * dpiY / 72) / 2 - offY;
        }
        else
        {
            s = Math.Min(printW / dpiX * 72 / pageW, printH / dpiY * 72 / pageH);
            x = (printW - pageW * s * dpiX / 72) / 2;
            y = (printH - pageH * s * dpiY / 72) / 2;
        }
        double destW = pageW * s * dpiX / 72, destH = pageH * s * dpiY / 72;

        // Render at the printer's resolution, at most 600 dpi, in strips so huge sheets don't need huge memory.
        // Only the part that lands inside the printable area is rendered (at 100 % a big sheet on small paper is cut).
        double r = Math.Min(Math.Min(dpiX, dpiY), 600);
        double scale = s * r / 72;                       // pixels per point
        int w = Math.Max(1, (int)Math.Round(pageW * scale));
        int h = Math.Max(1, (int)Math.Round(pageH * scale));
        double kx = destW / w, ky = destH / h;           // device pixels per rendered pixel
        int rx0 = Math.Clamp((int)Math.Floor((0 - x) / kx), 0, w), rx1 = Math.Clamp((int)Math.Ceiling((printW - x) / kx), 0, w);
        int ry0 = Math.Clamp((int)Math.Floor((0 - y) / ky), 0, h), ry1 = Math.Clamp((int)Math.Ceiling((printH - y) / ky), 0, h);
        int rw = rx1 - rx0;
        if (rw <= 0 || ry1 <= ry0) return s;

        int stripH = Math.Max(16, 8_000_000 / (rw * 4));
        int stride = (rw * 3 + 3) & ~3;
        var rgb = new byte[stride * stripH];
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = rw, biPlanes = 1, biBitCount = 24 };
        int dx0 = (int)Math.Round(x + rx0 * kx), dx1 = (int)Math.Round(x + rx1 * kx);

        for (int y0 = ry0; y0 < ry1; y0 += stripH)
        {
            int sh = Math.Min(stripH, ry1 - y0);
            var bgra = doc.Render(page, scale, rx0 / scale, y0 / scale, rw, sh);
            if (bgra == null) continue; // unreadable page: leave it blank
            for (int row = 0; row < sh; row++)
            {
                int si = row * rw * 4, di = row * stride;
                for (int col = 0; col < rw; col++, si += 4, di += 3)
                {
                    rgb[di] = bgra[si]; rgb[di + 1] = bgra[si + 1]; rgb[di + 2] = bgra[si + 2];
                }
            }
            bi.biHeight = -sh; // top-down
            int dy0 = (int)Math.Round(y + y0 * ky);
            int dy1 = (int)Math.Round(y + (y0 + sh) * ky);
            fixed (byte* bits = rgb)
            {
                var bip = bi;
                if (StretchDIBits(hdc, dx0, dy0, Math.Max(1, dx1 - dx0), Math.Max(1, dy1 - dy0),
                        0, 0, rw, sh, bits, &bip, DIB_RGB_COLORS, SRCCOPY) == 0)
                    throw new InvalidOperationException(L.T("The printer did not accept the page."));
            }
        }
        return s;
    }

    // ---------- Win32 ----------

    /// <summary>For the tests: PRINTDLGEX must be 136 bytes on 64-bit Windows, or the dialog refuses to open.</summary>
    public static int DialogStructSize => sizeof(PRINTDLGEX);

    const uint PD_NOSELECTION = 0x4, PD_PAGENUMS = 0x2, PD_RETURNDC = 0x100, PD_USEDEVMODECOPIESANDCOLLATE = 0x40000, PD_CURRENTPAGE = 0x400000;
    const uint START_PAGE_GENERAL = 0xFFFFFFFF, PD_RESULT_PRINT = 1;
    const uint DM_ORIENTATION = 0x1;
    const int DM_OUT_BUFFER = 2;
    const uint GMEM_MOVEABLE = 0x2;
    const int LOGPIXELSX = 88, LOGPIXELSY = 90, HORZRES = 8, VERTRES = 10,
        PHYSICALWIDTH = 110, PHYSICALHEIGHT = 111, PHYSICALOFFSETX = 112, PHYSICALOFFSETY = 113;
    const uint DIB_RGB_COLORS = 0, SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    struct PRINTPAGERANGE { public uint nFromPage, nToPage; }

    [StructLayout(LayoutKind.Sequential)]
    struct PRINTDLGEX
    {
        public uint lStructSize;
        public IntPtr hwndOwner, hDevMode, hDevNames, hDC;
        public uint Flags, Flags2, ExclusionFlags, nPageRanges, nMaxPageRanges;
        public IntPtr lpPageRanges;
        public uint nMinPage, nMaxPage, nCopies;
        public IntPtr hInstance, lpPrintTemplateName, lpCallback;
        public uint nPropertyPages;
        public IntPtr lphPropertyPages;
        public uint nStartPage, dwResultAction;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DOCINFOW { public int cbSize; public IntPtr lpszDocName, lpszOutput, lpszDatatype; public uint fwType; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [LibraryImport("comdlg32.dll")] private static partial int PrintDlgExW(PRINTDLGEX* pd);
    [LibraryImport("gdi32.dll", SetLastError = true)] private static partial int StartDocW(IntPtr hdc, DOCINFOW* di);
    [LibraryImport("gdi32.dll", SetLastError = true)] private static partial int StartPage(IntPtr hdc);
    [LibraryImport("gdi32.dll", SetLastError = true)] private static partial int EndPage(IntPtr hdc);
    [LibraryImport("gdi32.dll", SetLastError = true)] private static partial int EndDoc(IntPtr hdc);
    [LibraryImport("gdi32.dll")] private static partial int AbortDoc(IntPtr hdc);
    [LibraryImport("gdi32.dll")] private static partial int GetDeviceCaps(IntPtr hdc, int index);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(IntPtr hdc);
    [LibraryImport("gdi32.dll")] private static partial IntPtr ResetDCW(IntPtr hdc, IntPtr devMode);
    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial IntPtr CreateDCW(string driver, string device, string? output, IntPtr devMode);
    [LibraryImport("gdi32.dll")] private static partial int StretchDIBits(IntPtr hdc, int xDest, int yDest, int wDest, int hDest, int xSrc, int ySrc, int wSrc, int hSrc, void* bits, BITMAPINFOHEADER* bmi, uint usage, uint rop);
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)] private static partial int OpenPrinterW(string name, out IntPtr handle, IntPtr defaults);
    [LibraryImport("winspool.drv")] private static partial int ClosePrinter(IntPtr handle);
    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)] private static partial int DocumentPropertiesW(IntPtr hwnd, IntPtr printer, string name, IntPtr devModeOut, IntPtr devModeIn, int mode);
    [LibraryImport("kernel32.dll")] private static partial IntPtr GlobalLock(IntPtr h);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(IntPtr h);
    [LibraryImport("kernel32.dll")] private static partial IntPtr GlobalFree(IntPtr h);
    [LibraryImport("kernel32.dll")] private static partial IntPtr GlobalAlloc(uint flags, nuint bytes);
}
