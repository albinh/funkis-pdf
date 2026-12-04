using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FunkisPdf;

/// <summary>
/// Crash log. While the program runs it notes short "breadcrumbs" of what it does (file names only, never
/// full paths or contents) in session.log. When an unexpected error happens, a report with the error and the
/// last breadcrumbs is written to crash-*.txt. A crash that .NET cannot catch (e.g. inside PDFium) is noticed
/// at the next start: the "running" marker is still there, so the previous session.log becomes a report.
/// Nothing is ever sent anywhere.
/// Folder: %LOCALAPPDATA%\FunkisPdf\Logs (FUNKIS_LOGDIR overrides it).
/// </summary>
public static class Crash
{
    const int MaxBreadcrumbs = 5000, ReportBreadcrumbs = 200, KeepReports = 20;

    static readonly object Gate = new();
    static StreamWriter? _session;
    static int _lines;
    static bool _hooked;

    public static string Dir { get; private set; } = "";
    static string SessionFile => Path.Combine(Dir, "session.log");
    static string MarkerFile => Path.Combine(Dir, "running");

    /// <summary>Report written at startup because the previous session ended unexpectedly (null if it ended normally).</summary>
    public static string? PreviousCrash { get; private set; }

    /// <summary>Raised after a report has been written for an error the program survived: (error, report path).</summary>
    public static event Action<Exception, string>? Reported;

    public static string Version =>
        typeof(Crash).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public static void Start(string? dir = null)
    {
        lock (Gate)
        {
            _session?.Dispose();
            _session = null;
            _lines = 0;
            PreviousCrash = null;
            Dir = dir ?? (Environment.GetEnvironmentVariable("FUNKIS_LOGDIR") is { Length: > 0 } env ? env
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FunkisPdf", "Logs"));
            try
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(MarkerFile) && !OtherInstanceRunning() && File.Exists(SessionFile))
                {
                    var path = NewReportPath();
                    File.WriteAllText(path, Header("The previous session ended unexpectedly – the program closed without shutting down normally.")
                        + "\n--- Last actions ---\n" + Tail(File.ReadAllLines(SessionFile), ReportBreadcrumbs));
                    PreviousCrash = path;
                }
                File.WriteAllText(MarkerFile, Environment.ProcessId.ToString());
                _session = new StreamWriter(new FileStream(SessionFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                Prune();
            }
            catch (Exception) { /* logging must never stop the program */ }
        }
        Note($"started, version {Version}");

        if (_hooked) return;
        _hooked = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            // Fatal: the process is about to end. Write the report; the marker stays, so it is also noticed next time.
            if (e.ExceptionObject is Exception ex) Write(ex, "fatal error");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { e.SetObserved(); Report(e.Exception, "background task"); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
    }

    /// <summary>Normal shutdown: the session ended cleanly.</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (_session == null) return;
            try { _session.WriteLine($"{DateTime.Now:HH:mm:ss.fff} stopped"); _session.Dispose(); } catch (Exception) { }
            _session = null;
            try { File.Delete(MarkerFile); } catch (Exception) { }
        }
    }

    /// <summary>A breadcrumb: a short note of what the program is doing. File names only, no paths.</summary>
    public static void Note(string text)
    {
        lock (Gate)
        {
            if (_session == null || _lines >= MaxBreadcrumbs) return;
            try { _session.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}"); _lines++; } catch (Exception) { }
        }
    }

    /// <summary>Writes a report for an error the program survived, and tells the UI. Returns the report path.</summary>
    public static string? Report(Exception ex, string where)
    {
        // The same error can arrive more than once (e.g. from the UI thread and again as an unobserved task).
        if (!FirstTime(ex)) return null;
        var path = Write(ex, where);
        if (path != null) Reported?.Invoke(ex, path);
        return path;
    }

    /// <summary>Starts a task without waiting for it; if it fails, the error is reported instead of vanishing.</summary>
    public static async void Fire(Task task)
    {
        try { await task; }
        catch (Exception ex) { Report(ex, "action"); }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, object> Seen = new();

    static bool FirstTime(Exception ex)
    {
        lock (Seen)
        {
            // A wrapper (AggregateException) around errors already reported is not new.
            var inner = ex is AggregateException agg ? agg.Flatten().InnerExceptions.ToArray() : [ex];
            if (inner.Length > 0 && inner.All(e => Seen.TryGetValue(e, out _))) return false;
            foreach (var e in inner) Seen.AddOrUpdate(e, Seen);
            Seen.AddOrUpdate(ex, Seen);
            return true;
        }
    }

    static string? Write(Exception ex, string where)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var crumbs = File.Exists(SessionFile) ? Tail(ReadShared(SessionFile), ReportBreadcrumbs) : "";
                var path = NewReportPath();
                File.WriteAllText(path, Header($"Unexpected error ({where})") + "\n--- Error ---\n" + ex + "\n\n--- Last actions ---\n" + crumbs);
                _session?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} ERROR ({where}): {ex.GetType().Name}: {ex.Message} -> {Path.GetFileName(path)}");
                return path;
            }
            catch (Exception) { return null; }
        }
    }

    static string Header(string what) =>
        $"Funkis PDF {Version} – crash report\n{what}\n\n" +
        $"Time:     {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
        $"Windows:  {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})\n" +
        $".NET:     {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})\n" +
        $"Language: {System.Globalization.CultureInfo.CurrentUICulture.Name} / {System.Globalization.CultureInfo.CurrentCulture.Name}\n" +
        $"Uptime:   {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMinutes:0.0} min\n";

    static bool OtherInstanceRunning()
    {
        try
        {
            if (!int.TryParse(File.ReadAllText(MarkerFile).Trim(), out var pid) || pid == Environment.ProcessId) return false;
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName == Process.GetCurrentProcess().ProcessName;
        }
        catch (Exception) { return false; } // no such process
    }

    static string NewReportPath()
    {
        var stem = Path.Combine(Dir, $"crash-{DateTime.Now:yyyy-MM-dd-HHmmss}");
        var path = stem + ".txt";
        for (int i = 2; File.Exists(path); i++) path = $"{stem}-{i}.txt";
        return path;
    }

    static string[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    static string Tail(string[] lines, int n) => string.Join("\n", lines.Skip(Math.Max(0, lines.Length - n)).Select(l => l.TrimEnd('\r')));

    static void Prune()
    {
        foreach (var f in new DirectoryInfo(Dir).GetFiles("crash-*.txt").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepReports))
            try { f.Delete(); } catch (Exception) { }
    }
}
