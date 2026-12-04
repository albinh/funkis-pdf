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
    /// If anything fails, both the file and the view are restored.
    /// </summary>
    CommitResult Commit(EditState next)
    {
        LastError = null;
        FileStream fs;
        try { fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LastError = ex.Message; return CommitResult.CouldNotLock; }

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

            Backup();
            try
            {
                fs.Position = 0;
                fs.SetLength(0);
                fs.Write(bytes);
                fs.Flush(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                try { fs.Position = 0; fs.SetLength(0); fs.Write(DiskBytes); fs.Flush(true); } catch { /* the backup is there */ }
                Apply(prev);
                Changed?.Invoke();
                return CommitResult.Failed;
            }
            DiskBytes = bytes;
        }
        Changed?.Invoke();
        return CommitResult.Ok;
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
            rotated.Add(p);
        }
        Order = s.Order;
        Rotation = (int[])s.Rotation.Clone();
        LastRotated = rotated;
    }

    /// <summary>%LOCALAPPDATA%\FunkisPdf\Backup; FUNKIS_BACKUPDIR overrides it (used by the tests).</summary>
    public static string BackupDir => Environment.GetEnvironmentVariable("FUNKIS_BACKUPDIR") is { Length: > 0 } env ? env
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FunkisPdf", "Backup");

    /// <summary>Before the first edit: save the original in the backup folder. Removes backups older than 30 days.</summary>
    void Backup()
    {
        if (BackupPath != null) return;
        try
        {
            Directory.CreateDirectory(BackupDir);
            foreach (var f in Directory.EnumerateFiles(BackupDir))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) try { File.Delete(f); } catch { }
            var name = $"{DateTime.Now:yyyy-MM-dd HHmmss} {System.IO.Path.GetFileName(Path)}";
            var dest = System.IO.Path.Combine(BackupDir, name);
            File.WriteAllBytes(dest, Bytes);
            BackupPath = dest;
        }
        catch { /* en misslyckad säkerhetskopia ska inte stoppa ändringen */ }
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

    /// <summary>Keep scales and measurements from an earlier session of the same file (if the page count is the same).</summary>
    public void InheritFrom(DocumentSession old, IReadOnlyList<int>? oldOrderAtSave = null)
    {
        if (oldOrderAtSave != null)
        {
            // After saving: old source page -> new position.
            var map = new Dictionary<int, int>();
            for (int i = 0; i < oldOrderAtSave.Count; i++) map[oldOrderAtSave[i]] = i;
            foreach (var (k, v) in old.Scales) if (map.TryGetValue(k, out var n) && n < Doc.PageCount) Scales[n] = v;
            foreach (var m in old.Measurements) if (map.TryGetValue(m.Page, out var n) && n < Doc.PageCount) { m.Page = n; Measurements.Add(m); }
        }
        else if (old.Doc.PageCount == Doc.PageCount)
        {
            foreach (var (k, v) in old.Scales) Scales[k] = v;
            Measurements.AddRange(old.Measurements);
        }
    }

    public void Dispose()
    {
        Doc.Dispose();
    }
}
