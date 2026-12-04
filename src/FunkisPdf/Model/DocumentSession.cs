using FunkisPdf.Pdf;

namespace FunkisPdf.Model;

public enum CommitResult { Ok, CouldNotLock, ChangedOnDisk, Failed }

/// <summary>
/// An open file. The file is read into memory and released immediately. Every page edit is saved at once:
/// the file is locked, checked against what we last saw, written and released – all in one go. If it
/// cannot be locked, nothing is changed at all. So there are never any unsaved changes.
/// </summary>
public sealed class DocumentSession : IDisposable
{
    public string Path { get; private set; }
    /// <summary>The document as it was when opened. Edits are order + rotation on top of this.</summary>
    public PdfDoc Doc { get; }
    public byte[] Bytes => Doc.Bytes;
    /// <summary>What (as far as we know) is on disk right now: the original or what we last wrote.</summary>
    public byte[] DiskBytes { get; private set; }

    /// <summary>Display order: indices into the source document.</summary>
    public List<int> Order { get; private set; }
    /// <summary>Extra rotation per source page, in quarter turns clockwise (0–3).</summary>
    public int[] Rotation { get; private set; }
    /// <summary>Source pages whose rotation changed in the last edit (so they can be redrawn).</summary>
    public IReadOnlyList<int> LastRotated { get; private set; } = [];

    sealed record EditState(List<int> Order, int[] Rotation);
    readonly Stack<EditState> _undo = new();
    readonly Stack<EditState> _redo = new();

    public List<Measurement> Measurements { get; } = [];
    /// <summary>Millimetres per point for each source page that has a scale.</summary>
    public Dictionary<int, double> Scales { get; } = new();

    /// <summary>The file differs from how it was when opened.</summary>
    public bool IsDirty => !IsIdentity(Order, Doc.PageCount) || Rotation.Any(r => r != 0);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int PageCount => Order.Count;
    public string? LastError { get; private set; }
    public string? BackupPath { get; private set; }

    public event Action? Changed;

    DocumentSession(string path, PdfDoc doc)
    {
        Path = path;
        Doc = doc;
        DiskBytes = doc.Bytes;
        Order = Enumerable.Range(0, doc.PageCount).ToList();
        Rotation = new int[doc.PageCount];
    }

    public static DocumentSession Open(string path) => FromBytes(path, ReadShared(path));

    public static DocumentSession FromBytes(string path, byte[] bytes) => new(path, PdfDoc.Load(bytes));

    /// <summary>Reads the file without stopping other programs from writing or deleting it.</summary>
    public static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[fs.Length];
        fs.ReadExactly(buf);
        return buf;
    }

    static bool IsIdentity(List<int> order, int n)
    {
        if (order.Count != n) return false;
        for (int i = 0; i < n; i++) if (order[i] != i) return false;
        return true;
    }

    EditState Current => new(Order, (int[])Rotation.Clone());

    public CommitResult SetOrder(List<int> order) =>
        order.SequenceEqual(Order) ? CommitResult.Ok : Push(new EditState(order, (int[])Rotation.Clone()));

    /// <summary>Turns source pages <paramref name="quarterTurns"/> quarter turns (positive = clockwise).</summary>
    public CommitResult RotatePages(IEnumerable<int> srcPages, int quarterTurns)
    {
        var rot = (int[])Rotation.Clone();
        foreach (var p in srcPages.Distinct()) rot[p] = ((rot[p] + quarterTurns) % 4 + 4) % 4;
        return Push(new EditState(Order, rot));
    }

    /// <summary>Writes the file back exactly as it was when opened (can be undone).</summary>
    public CommitResult RestoreOriginal() =>
        IsDirty ? Push(new EditState(Enumerable.Range(0, Doc.PageCount).ToList(), new int[Doc.PageCount])) : CommitResult.Ok;

    CommitResult Push(EditState next)
    {
        var prev = Current;
        var r = Commit(next);
        if (r == CommitResult.Ok) { _undo.Push(prev); _redo.Clear(); }
        return r;
    }

    public CommitResult Undo()
    {
        if (_undo.Count == 0) return CommitResult.Ok;
        var prev = Current;
        var r = Commit(_undo.Peek());
        if (r == CommitResult.Ok) { _undo.Pop(); _redo.Push(prev); }
        return r;
    }

    public CommitResult Redo()
    {
        if (_redo.Count == 0) return CommitResult.Ok;
        var prev = Current;
        var r = Commit(_redo.Peek());
        if (r == CommitResult.Ok) { _redo.Pop(); _undo.Push(prev); }
        return r;
    }

    /// <summary>
    /// Lock the file, check that it is as we last saw it, write the new state and release the lock.
    /// The new version is written in full to a temporary file next to the original, which then replaces the
    /// original in one step – so the original is never half-written, even if the program or the disk goes away
    /// in the middle. If anything fails, both the file and the view are left as they were.
    /// </summary>
    CommitResult Commit(EditState next)
    {
        LastError = null;
        FileStream fs;
        // FileShare.Delete lets us replace the file while we hold it; nobody else can write to it meanwhile.
        try { fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LastError = ex.Message; return CommitResult.CouldNotLock; }

        string? tmp = null;
        using (fs)
        {
            try
            {
                if (fs.Length != DiskBytes.Length) return CommitResult.ChangedOnDisk;
                var buf = new byte[fs.Length];
                fs.ReadExactly(buf);
                if (!buf.AsSpan().SequenceEqual(DiskBytes)) return CommitResult.ChangedOnDisk;
            }
            catch (IOException ex) { LastError = ex.Message; return CommitResult.Failed; }

            var prev = Current;
            Apply(next);
            byte[] bytes;
            try { bytes = IsDirty ? Doc.SaveEdited(Order, Rotation) : Bytes; }
            catch (Exception ex) { LastError = ex.Message; Apply(prev); Changed?.Invoke(); return CommitResult.Failed; }

            // No change to the file without a copy of the original to go back to.
            if (!Backup(out var backupError))
            {
                LastError = L.F("Could not make a backup copy of the original, so the file was not changed. ({0})", backupError);
                Apply(prev);
                Changed?.Invoke();
                return CommitResult.Failed;
            }
            try
            {
                tmp = TempPathNextTo(Path);
                using (var t = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    t.Write(bytes);
                    t.Flush(true);
                }
                ReplaceWith(tmp, Path);
                tmp = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                if (tmp != null) try { File.Delete(tmp); } catch { }
                Apply(prev);
                Changed?.Invoke();
                return CommitResult.Failed;
            }
            DiskBytes = bytes;
        }
        Changed?.Invoke();
        return CommitResult.Ok;
    }

    /// <summary>A new, hidden-ish temporary file name in the same folder (so the replace is a rename, not a copy).</summary>
    static string TempPathNextTo(string path) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!,
            $"~{System.IO.Path.GetFileName(path)}.{Guid.NewGuid().ToString("N")[..8]}.funkis-tmp");

    /// <summary>
    /// Puts the finished temporary file in place of the original. File.Replace keeps the original's creation
    /// time, attributes and permissions; some network drives don't support it, so fall back to a plain move.
    /// </summary>
    static void ReplaceWith(string tmp, string path)
    {
        try { File.Replace(tmp, path, null, ignoreMetadataErrors: true); }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException && File.Exists(tmp))
        {
            File.Move(tmp, path, overwrite: true);
        }
    }

    void Apply(EditState s)
    {
        var rotated = new List<int>();
        for (int p = 0; p < s.Rotation.Length; p++)
        {
            int delta = ((s.Rotation[p] - Rotation[p]) % 4 + 4) % 4;
            if (delta == 0) continue;
            var oldSize = Doc.PageSizes[p];
            Doc.SetExtraRotation(p, s.Rotation[p]);
            RotateMeasurements(p, delta, oldSize);
            _fingerprints.Remove(p);
            rotated.Add(p);
        }
        Order = s.Order;
        Rotation = (int[])s.Rotation.Clone();
        LastRotated = rotated;
    }

    /// <summary>%LOCALAPPDATA%\FunkisPdf\Backup; FUNKIS_BACKUPDIR overrides it (used by the tests).</summary>
    public static string BackupDir => Environment.GetEnvironmentVariable("FUNKIS_BACKUPDIR") is { Length: > 0 } env ? env
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FunkisPdf", "Backup");

    /// <summary>
    /// Before the first edit: save the original in the backup folder. Returns false (and the edit is not made)
    /// if that fails. A backup is never overwritten: files with the same name from different folders, edited in
    /// the same second, get " (2)", " (3)" … Removes backups older than 30 days.
    /// </summary>
    bool Backup(out string? error)
    {
        error = null;
        if (BackupPath != null && File.Exists(BackupPath)) return true;
        try
        {
            Directory.CreateDirectory(BackupDir);
            foreach (var f in Directory.EnumerateFiles(BackupDir))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) try { File.Delete(f); } catch { }

            var stem = $"{DateTime.Now:yyyy-MM-dd HHmmss} {System.IO.Path.GetFileNameWithoutExtension(Path)}";
            var ext = System.IO.Path.GetExtension(Path);
            for (int n = 1; n < 1000; n++)
            {
                var dest = System.IO.Path.Combine(BackupDir, n == 1 ? stem + ext : $"{stem} ({n}){ext}");
                FileStream b;
                try { b = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (File.Exists(dest)) { continue; }
                try
                {
                    using (b) { b.Write(Bytes); b.Flush(true); }
                }
                catch { try { File.Delete(dest); } catch { } throw; }
                BackupPath = dest;
                return true;
            }
            error = "no free file name";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Measurement points are in the page's display coordinates – turn them with the page.</summary>
    void RotateMeasurements(int page, int quarterTurnsCw, Avalonia.Size size)
    {
        foreach (var m in Measurements.Where(m => m.Page == page))
        {
            var s = size;
            for (int k = 0; k < quarterTurnsCw; k++)
            {
                for (int i = 0; i < m.Points.Count; i++)
                    m.Points[i] = new Avalonia.Point(s.Height - m.Points[i].Y, m.Points[i].X);
                s = new Avalonia.Size(s.Height, s.Width);
            }
        }
    }

    /// <summary>Save a copy with the current pages under another name.</summary>
    public byte[] SaveAs(string newPath)
    {
        var bytes = IsDirty ? Doc.SaveEdited(Order, Rotation) : Bytes;
        var tmp = newPath + ".tmp-pdflasare";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, newPath, overwrite: true);
        return bytes;
    }

    readonly Dictionary<int, int> _fingerprints = new();

    /// <summary>What is on a source page as it is shown now (see <see cref="PdfDoc.PageFingerprint"/>), cached.</summary>
    int Fingerprint(int page)
    {
        if (!_fingerprints.TryGetValue(page, out var f)) _fingerprints[page] = f = Doc.PageFingerprint(page);
        return f;
    }

    IEnumerable<int> PagesWithData => Scales.Keys.Concat(Measurements.Select(m => m.Page)).Distinct();

    /// <summary>Works out the page fingerprints <see cref="InheritFrom"/> needs. Slow for big drawings, so call it off the UI thread.</summary>
    public void PrepareInherit(DocumentSession old)
    {
        var pages = old.PagesWithData.ToList();
        if (pages.Count == 0) return;
        foreach (var p in pages) old.Fingerprint(p);
        for (int i = 0; i < Doc.PageCount; i++) Fingerprint(i);
    }

    /// <summary>
    /// Keep scales, measurements and sketches from an earlier session of the same file. A page number only
    /// says where a page is, not what is on it, so each page is followed by its content: what was on a page
    /// that is still there unchanged (even if moved) is kept; what was on a page that changed or disappeared
    /// is dropped rather than shown on a different drawing. <paramref name="oldOrderAtSave"/> is where each old
    /// page was expected to end up (after our own page edits); it only decides between identical pages.
    /// Returns how many measurements, sketches and scales were dropped.
    /// </summary>
    public int InheritFrom(DocumentSession old, IReadOnlyList<int>? oldOrderAtSave = null)
    {
        var expected = new Dictionary<int, int>();
        if (oldOrderAtSave != null) for (int i = 0; i < oldOrderAtSave.Count; i++) expected[oldOrderAtSave[i]] = i;
        else for (int i = 0; i < old.Doc.PageCount; i++) expected[i] = i;

        var map = new Dictionary<int, int>();
        foreach (var k in old.PagesWithData)
        {
            int fp = old.Fingerprint(k);
            if (fp == -1) continue; // a page PDFium can't read – nothing to recognise it by
            var candidates = Enumerable.Range(0, Doc.PageCount).Where(i => Fingerprint(i) == fp).ToList();
            if (expected.TryGetValue(k, out var e) && candidates.Contains(e)) map[k] = e;
            else if (candidates.Count == 1) map[k] = candidates[0];
        }

        int dropped = 0;
        foreach (var (k, v) in old.Scales)
            if (map.TryGetValue(k, out var n)) Scales[n] = v; else dropped++;
        foreach (var m in old.Measurements)
            if (map.TryGetValue(m.Page, out var n)) { m.Page = n; Measurements.Add(m); } else dropped++;
        return dropped;
    }

    public void Dispose()
    {
        Doc.Dispose();
    }
}
