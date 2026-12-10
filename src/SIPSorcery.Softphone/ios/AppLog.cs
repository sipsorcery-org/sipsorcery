using System.Text;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app's own log. A TestFlight build has no debugger or console to read, so everything worth
/// knowing about a call goes here: shown on the screen, kept in a file across launches (so the
/// log of a run that crashed is still there on the next), and sent from the share sheet.
/// </summary>
/// <remarks>
/// <see cref="Write"/> lines go to the screen and the file; <see cref="Detail"/> text (whole SIP
/// messages, readings every second) to the file only. Thread-safe: written from SIP, RTP, audio
/// and timer threads. Nothing here is iOS-specific, so the Windows test harness uses it too.
/// </remarks>
public static class AppLog
{
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private const int KeepBytes = 2 * 1024 * 1024;
    private const int KeepLines = 1000;

    private static readonly object _lock = new();
    private static readonly Queue<string> _lines = new();
    private static StreamWriter? _file;

    /// <summary>The log file, or null before <see cref="Start"/>.</summary>
    public static string? FilePath { get; private set; }

    /// <summary>A line for the screen. Raised on the thread that wrote it.</summary>
    public static event Action<string>? LineAdded;

    /// <summary>
    /// Opens the log file in <paramref name="directory"/>, appending to it. A file grown past
    /// 4 MB keeps its last 2 MB.
    /// </summary>
    public static void Start(string directory, string header)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(directory);
            FilePath = Path.Combine(directory, "softphone.log");
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxFileBytes)
                {
                    using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read);
                    fs.Seek(-KeepBytes, SeekOrigin.End);
                    var tail = new byte[KeepBytes];
                    fs.ReadExactly(tail);
                    fs.Close();
                    // Start at a line.
                    int nl = Array.IndexOf(tail, (byte)'\n');
                    File.WriteAllBytes(FilePath, tail.AsSpan(nl + 1).ToArray());
                }
                _file = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
                _file.WriteLine();
                _file.WriteLine(new string('=', 100));
            }
            catch (Exception ex)
            {
                _file = null;
                Enqueue($"{Stamp()} log file not opened: {ex.GetType().Name}: {ex.Message}");
            }
        }
        Write(header);
    }

    /// <summary>A line for the screen and the file.</summary>
    public static void Write(string text)
    {
        var line = $"{Stamp()} {text}";
        lock (_lock)
        {
            Enqueue(line);
            try { _file?.WriteLine(line); } catch { }
        }
        LineAdded?.Invoke(line);
    }

    /// <summary>Text for the file only: whole SIP messages, readings.</summary>
    public static void Detail(string text)
    {
        lock (_lock)
        {
            try { _file?.WriteLine($"{Stamp()} {text}"); } catch { }
        }
    }

    /// <summary>The lines written since launch, for the screen (the last 1,000).</summary>
    public static string[] Lines()
    {
        lock (_lock) return _lines.ToArray();
    }

    /// <summary>
    /// A copy of the log file to share, named for the build and the time, in <paramref name="directory"/>.
    /// </summary>
    public static string? SnapshotForSharing(string directory, string build)
    {
        lock (_lock)
        {
            if (FilePath == null || !File.Exists(FilePath)) return null;
            try { _file?.Flush(); } catch { }
            Directory.CreateDirectory(directory);
            foreach (var old in Directory.GetFiles(directory, "Softphone-*.log")) try { File.Delete(old); } catch { }
            var copy = Path.Combine(directory, $"Softphone-{build}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            using (var src = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var dst = File.Create(copy)) src.CopyTo(dst);
            return copy;
        }
    }

    private static void Enqueue(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > KeepLines) _lines.Dequeue();
    }

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff");
}
