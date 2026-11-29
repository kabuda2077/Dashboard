using System.Text;
using System.Threading.Channels;

namespace Dashboard.Diagnostics;

internal static class HostLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private const int ArchiveCount = 3;
    internal const int MaxEntryLength = 8192;
    private const string TruncationMarker = "...[truncated]";

    private static readonly Lock WriteLock = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Channel<string> Queue = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false
    });

    private static readonly Task PumpTask = Task.Run(PumpAsync);
    private static int _diagnosticEnabled = DefaultDiagnostic ? 1 : 0;
    private static string _logDirectory = AppSettings.LogDirectory;

#if DEBUG
    private const bool DefaultDiagnostic = true;
#else
    private const bool DefaultDiagnostic = false;
#endif

    public static string MainLogPath => Path.Combine(_logDirectory, "dashboard.log");
    public static string CrashLogPath => Path.Combine(_logDirectory, "crash.log");

    public static void Configure(bool enableDiagnostic, string? logDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            _logDirectory = Path.GetFullPath(logDirectory);
        }

        Volatile.Write(ref _diagnosticEnabled, DefaultDiagnostic || enableDiagnostic ? 1 : 0);
    }

    public static void Diagnostic(string category, string message)
    {
        if (Volatile.Read(ref _diagnosticEnabled) != 0)
        {
            Enqueue("DBG", category, message, null);
        }
    }

    public static void Info(string category, string message) => Enqueue("INF", category, message, null);

    public static void Warn(string category, string message) => Enqueue("WRN", category, message, null);

    public static void Error(string category, string message, Exception? exception = null) =>
        Enqueue("ERR", category, message, exception);

    public static void Crash(string category, string message, Exception exception)
    {
        WriteToFile(CrashLogPath, FormatEntry("CRT", category, message, exception));
    }

    public static void Shutdown(TimeSpan timeout)
    {
        Queue.Writer.TryComplete();
        try { PumpTask.Wait(timeout); }
        catch { }
    }

    internal static string FormatEntryForTest(string level, string category, string message, Exception? exception = null) =>
        FormatEntry(level, category, message, exception);

    internal static void WriteEntryToFile(string path, string content) => WriteToFile(path, content);

    internal static string Truncate(string text)
    {
        if (text.Length <= MaxEntryLength) return text;
        var keep = MaxEntryLength - TruncationMarker.Length;
        return string.Concat(text.AsSpan(0, keep), TruncationMarker);
    }

    private static void Enqueue(string level, string category, string message, Exception? exception)
    {
        Queue.Writer.TryWrite(FormatEntry(level, category, message, exception));
    }

    private static string FormatEntry(string level, string category, string message, Exception? exception)
    {
        var body = exception is null
            ? $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {message}"
            : $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {message}{Environment.NewLine}{exception}";
        return Truncate(body) + Environment.NewLine;
    }

    private static async Task PumpAsync()
    {
        await foreach (var entry in Queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            WriteToFile(MainLogPath, entry);
        }
    }

    private static void WriteToFile(string path, string content)
    {
        try
        {
            lock (WriteLock)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                RotateIfNeeded(path, Utf8NoBom.GetByteCount(content));
                File.AppendAllText(path, content, Utf8NoBom);
            }
        }
        catch
        {
            // Never recurse or crash on logging I/O failure.
        }
    }

    private static void RotateIfNeeded(string path, int incomingBytes)
    {
        if (!File.Exists(path) || new FileInfo(path).Length + incomingBytes <= MaxLogBytes)
        {
            return;
        }

        var oldest = ArchivePath(path, ArchiveCount);
        if (File.Exists(oldest)) File.Delete(oldest);

        for (var i = ArchiveCount - 1; i >= 1; i--)
        {
            var src = ArchivePath(path, i);
            if (File.Exists(src)) File.Move(src, ArchivePath(path, i + 1), overwrite: true);
        }

        File.Move(path, ArchivePath(path, 1), overwrite: true);
    }

    private static string ArchivePath(string path, int index)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        return Path.Combine(dir, $"{name}.{index}{ext}");
    }
}
