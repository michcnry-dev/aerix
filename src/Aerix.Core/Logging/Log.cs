using System.Diagnostics;
using System.Text;

namespace Aerix.Core.Logging;

/// <summary>Severity of a log entry.</summary>
public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

/// <summary>
/// Thread-safe file logger. Writes one file per day to <see cref="AppPaths.LogDirectory"/>
/// and keeps the last 14 days. Logging never throws: a failure to write a log line must
/// never take the application down.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _directory;
    private const int RetentionDays = 14;

    /// <summary>Raised after every entry is written (used by the in-app log viewer).</summary>
    public static event Action<string>? EntryWritten;

    /// <summary>Folder the logger writes to, or null before <see cref="Initialize"/>.</summary>
    public static string? Directory => _directory;

    /// <summary>Path of today's log file.</summary>
    public static string CurrentFile =>
        Path.Combine(_directory ?? AppPaths.LogDirectory, $"aerix-{DateTime.Now:yyyyMMdd}.log");

    /// <summary>Prepares the log folder and removes files older than the retention period.</summary>
    public static void Initialize(string directory)
    {
        _directory = directory;
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            foreach (var file in System.IO.Directory.GetFiles(directory, "aerix-*.log"))
            {
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-RetentionDays))
                    File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Log initialisation failed: {ex}");
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message, null);
    public static void Info(string message) => Write(LogLevel.Info, message, null);
    public static void Warning(string message, Exception? ex = null) => Write(LogLevel.Warning, message, ex);
    public static void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);

    /// <summary>Returns up to <paramref name="maxLines"/> lines from the end of today's log.</summary>
    public static IReadOnlyList<string> ReadRecentLines(int maxLines)
    {
        try
        {
            lock (Gate)
            {
                if (!File.Exists(CurrentFile)) return Array.Empty<string>();
                var lines = File.ReadAllLines(CurrentFile, Encoding.UTF8);
                return lines.Skip(Math.Max(0, lines.Length - maxLines)).ToArray();
            }
        }
        catch (Exception ex)
        {
            return new[] { $"Could not read log file: {ex.Message}" };
        }
    }

    private static void Write(LogLevel level, string message, Exception? ex)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant(),-7}] {message}";
        if (ex != null) line += Environment.NewLine + "    " + ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");

        System.Diagnostics.Debug.WriteLine(line);
        if (_directory == null) return;

        try
        {
            lock (Gate)
            {
                File.AppendAllText(CurrentFile, line + Environment.NewLine, Encoding.UTF8);
            }
            EntryWritten?.Invoke(line);
        }
        catch (Exception writeError)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to write log: {writeError.Message}");
        }
    }
}
