using System.Runtime.InteropServices;

namespace FunkisPdf.UI;

/// <summary>Where images of the view are saved: Windows' own Screenshots folder (like the Snipping Tool).</summary>
static partial class Screenshots
{
    static readonly Guid FolderId = new("b7bede81-df94-4682-a7d8-57a52620b86f"); // FOLDERID_Screenshots

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string Folder()
    {
        // FUNKIS_SCREENSHOTS=<folder> overrides it (used by the tests).
        string? dir = Environment.GetEnvironmentVariable("FUNKIS_SCREENSHOTS") is { Length: > 0 } env ? env : null;
        if (dir == null && OperatingSystem.IsWindows())
        {
            try
            {
                // KF_FLAG_CREATE: create the folder if it doesn't exist yet.
                if (SHGetKnownFolderPath(FolderId, 0x00008000, IntPtr.Zero, out var p) == 0)
                {
                    dir = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                }
            }
            catch (Exception) { }
        }
        dir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>"A-101 plan – page 2 2026-12-03 153012.png", never overwriting an existing file.</summary>
    public static string NewPath(string? pdfPath, int pageNumber)
    {
        var name = pdfPath != null ? Path.GetFileNameWithoutExtension(pdfPath) + " – " + L.F("page {0}", pageNumber) : "Funkis PDF";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        var dir = Folder();
        var stem = $"{name} {DateTime.Now:yyyy-MM-dd HHmmss}";
        var path = Path.Combine(dir, stem + ".png");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stem} ({i}).png");
        return path;
    }
}
