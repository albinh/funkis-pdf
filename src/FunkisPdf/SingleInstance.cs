using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FunkisPdf;

/// <summary>
/// The program runs as a single process per user. When you double-click a PDF while the program is
/// already running, the new process hands the path to the running one (through a named pipe that only
/// the same user can reach) and exits at once. That is faster, and a file that is already open is
/// found in its window.
/// </summary>
static partial class SingleInstance
{
    const string Header = "FUNKIS/1";
    static Mutex? _mutex;

    // Unique per user. The mutex is also per logon session ("Local\").
    static readonly string Id = Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
    static string PipeName => "FunkisPdf-" + Id;
    static string MutexName => (OperatingSystem.IsWindows() ? @"Local\" : "") + "FunkisPdf-" + Id;

    /// <summary>Returns true if another instance received the files (then this process should exit).</summary>
    public static bool TryForward(string[] args)
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool first);
            if (first) return false;
        }
        catch { return false; } // better an extra process than none at all

        // The paths are relative to this process's working directory: make them absolute before handing over.
        var paths = args.Where(a => !a.StartsWith('-')).Select(a => { try { return Path.GetFullPath(a); } catch { return a; } }).ToList();
        var message = Header + "\n" + string.Join("\n", paths);

        // The first instance may still be starting up: keep trying for a while.
        var until = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                c.Connect(250);
                // Let the other process bring its window to the front (Windows doesn't allow it otherwise).
                if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
                var bytes = Encoding.UTF8.GetBytes(message);
                c.Write(bytes);
                c.Flush();
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { break; }
        }
        return false;
    }

    /// <summary>Receives paths from later launches. <paramref name="onOpen"/> is called on a background thread.</summary>
    public static void Listen(Action<string[]> onOpen)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    s.WaitForConnection();
                    using var ms = new MemoryStream();
                    var buf = new byte[8192];
                    int n;
                    while ((n = s.Read(buf)) > 0 && ms.Length < 1 << 20) ms.Write(buf, 0, n);
                    var lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n');
                    if (lines.Length == 0 || lines[0] != Header) continue;
                    onOpen(lines.Skip(1).Where(l => l.Length > 0).ToArray());
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { return; } // someone else has the name: give up quietly
            }
        }) { IsBackground = true, Name = "FunkisPdf-pipe" };
        t.Start();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
