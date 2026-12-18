using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Application-wide log for anything outside a patch session: startup, app discovery, ADB, plugin loading,
/// unhandled exceptions. Written to Logs/installer.log so problems that happen before patching leave a trace.
/// </summary>
public static class AppLog
{
    public const string FileName = "installer.log";
    private const long MaxSize = 1024 * 1024;

    private static readonly object _lock = new();
    private static string? _path;

    public static string Path
    {
        get
        {
            lock (_lock)
                return _path ??= System.IO.Path.Combine(AppPaths.LogsDirectory, FileName);
        }
    }

    /// <summary>
    /// Logger adapter for Core APIs that take an <see cref="IPatchLogger"/>.
    /// </summary>
    public static IPatchLogger Logger { get; } = new Adapter();

    public static void Info(string message) => Write(PatchLogLevel.Info, message);
    public static void Warning(string message) => Write(PatchLogLevel.Warning, message);
    public static void Error(string message, Exception? exception = null) => Write(PatchLogLevel.Error, exception == null ? message : $"{message}\n{exception}");

    public static void Write(PatchLogLevel level, string message)
    {
        string line = LogFormat.Line(DateTime.Now, level, message);
        System.Diagnostics.Debug.WriteLine(line);

        try
        {
            lock (_lock)
            {
                string path = _path ??= System.IO.Path.Combine(AppPaths.LogsDirectory, FileName);

                // Simple size cap: keep one previous file.
                FileInfo info = new(path);
                if (info.Exists && info.Length > MaxSize)
                    File.Move(path, path + ".old", true);

                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }

    /// <summary>
    /// After storage access is granted the shared logs directory becomes writable; re-resolve it.
    /// </summary>
    public static void ResetPath()
    {
        lock (_lock)
            _path = null;
    }

    private sealed class Adapter : IPatchLogger
    {
        public void Log(string message) => Write(PatchLogLevel.Info, message);
        public void Log(PatchLogLevel level, string message) => Write(level, message);
    }
}
