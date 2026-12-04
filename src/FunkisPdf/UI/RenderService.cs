using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using FunkisPdf.Pdf;

namespace FunkisPdf.UI;

/// <summary>
/// A background thread that renders pages. Three queues by priority: detail (what is visible, at sharp resolution),
/// preview (the whole page at low resolution) and thumbnails. Each queue is replaced entirely on a new request,
/// so old, stale jobs never block.
/// </summary>
public sealed class RenderService : IDisposable
{
    public enum Kind { Detail, Preview, Thumb }

    public sealed record Job(Kind Kind, int Page, double Scale, Rect Region, int W, int H)
    {
        public int Gen { get; init; }
    }

    public event Action<Job, Bitmap>? Completed;

    readonly object _q = new();
    readonly AutoResetEvent _signal = new(false);
    readonly Thread _thread;
    List<Job> _detail = [], _preview = [], _thumb = [];
    PdfDoc? _doc;
    int _gen;
    volatile bool _stop;

    public RenderService()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "PdfRender", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public int Generation { get { lock (_q) return _gen; } }

    public void SetDocument(PdfDoc? doc)
    {
        lock (_q)
        {
            _doc = doc;
            _gen++;
            _detail = []; _preview = []; _thumb = [];
        }
    }

    /// <summary>Discards all running and queued jobs (e.g. when a page has been rotated).</summary>
    public void Invalidate()
    {
        lock (_q) { _gen++; _detail = []; _preview = []; _thumb = []; }
    }

    public void SetJobs(Kind kind, List<Job> jobs)
    {
        lock (_q)
        {
            var list = jobs.Select(j => j with { Gen = _gen }).ToList();
            switch (kind)
            {
                case Kind.Detail: _detail = list; break;
                case Kind.Preview: _preview = list; break;
                default: _thumb = list; break;
            }
        }
        _signal.Set();
    }

    void Loop()
    {
        while (!_stop)
        {
            Job? job = null;
            PdfDoc? doc;
            int gen;
            lock (_q)
            {
                doc = _doc; gen = _gen;
                foreach (var l in new[] { _detail, _preview, _thumb })
                    if (l.Count > 0) { job = l[0]; l.RemoveAt(0); break; }
            }
            if (job == null) { _signal.WaitOne(); continue; }
            if (doc == null || job.Gen != gen) continue;

            byte[]? px = null;
            try { px = doc.Render(job.Page, job.Scale, job.Region.X, job.Region.Y, job.W, job.H); }
            catch { /* e.g. a damaged page – skip it */ }
            if (px == null) continue;

            var bmp = ToBitmap(px, job.W, job.H);
            Dispatcher.UIThread.Post(() =>
            {
                if (job.Gen == Generation) Completed?.Invoke(job, bmp);
                else bmp.Dispose();
            }, DispatcherPriority.Background);
        }
    }

    internal static Bitmap ToBitmap(byte[] px, int w, int h)
    {
        var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = wb.Lock();
        if (fb.RowBytes == w * 4)
            Marshal.Copy(px, 0, fb.Address, px.Length);
        else
            for (int y = 0; y < h; y++)
                Marshal.Copy(px, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        return wb;
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
    }
}
