using MelonLoader.Installer.Core;
using System.Text;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Logger for one patch or restore. Writes a timestamped, levelled log file that starts with a diagnostics header,
/// and raises <see cref="EntryLogged"/> so the console page can show the same lines.
/// </summary>
public sealed class SessionLogger : IPatchLogger, IDisposable
{
    private const int MaxLogFiles = 30;

    private readonly object _lock = new();
    private readonly StreamWriter? _writer;
    private readonly List<LogEntry> _entries = [];
    private bool _disposed;

    public string LogPath { get; }

    /// <summary>
    /// Everything logged so far, including debug lines.
    /// </summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get { lock (_lock) return _entries.ToArray(); }
    }

    public event Action<LogEntry>? EntryLogged;

    public SessionLogger(string operation, string target)
    {
        string logsDirectory = AppPaths.LogsDirectory;
        PruneOldLogs(logsDirectory);

        string safeTarget = string.Concat(target.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        LogPath = Path.Combine(logsDirectory, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{operation}_{safeTarget}.log");

        try
        {
            FileStream stream = new(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception ex)
        {
            // Keep going without a file; the console still shows everything.
            AppLog.Error($"Could not create log file {LogPath}", ex);
        }
    }

    /// <summary>
    /// Writes the "=== Environment ===" block at the top of the log file so whoever reads it knows what device,
    /// app and target it came from. Shown in the console as debug lines.
    /// </summary>
    public void WriteHeader(string title, IEnumerable<KeyValuePair<string, string>> details)
    {
        StringBuilder sb = new();
        sb.AppendLine($"=== {title} ===");
        foreach (var (key, value) in details)
            sb.AppendLine($"{key,-22}: {value}");
        sb.Append(new string('=', title.Length + 8));

        Log(PatchLogLevel.Debug, sb.ToString());
    }

    public void Log(string message) => Log(PatchLogLevel.Info, message);

    public void Log(PatchLogLevel level, string message)
    {
        LogEntry entry = new(DateTime.Now, level, message);

        lock (_lock)
        {
            if (_disposed)
                return;

            _entries.Add(entry);
            try
            {
                _writer?.WriteLine(entry.ToString());
            }
            catch (IOException)
            {
                // Storage went away mid-patch; nothing useful to do here.
            }
        }

        System.Diagnostics.Debug.WriteLine(entry.ToString());
        EntryLogged?.Invoke(entry);
    }

    public string GetFullText()
    {
        lock (_lock)
            return string.Join(Environment.NewLine, _entries.Select(e => e.ToString()));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            _writer?.Dispose();
        }
    }

    private static void PruneOldLogs(string directory)
    {
        try
        {
            var old = new DirectoryInfo(directory).GetFiles("*.log")
                .Where(f => f.Name != AppLog.FileName)
                .OrderByDescending(f => f.CreationTimeUtc)
                .Skip(MaxLogFiles - 1);

            foreach (FileInfo file in old)
                file.Delete();
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Could not prune old logs: {ex.Message}");
        }
    }
}
