using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// One line in the patching console.
/// </summary>
public sealed class LogEntry(DateTime timestamp, PatchLogLevel level, string message)
{
    public DateTime Timestamp { get; } = timestamp;
    public PatchLogLevel Level { get; } = level;
    public string Message { get; } = message;

    public string TimeText => Timestamp.ToString("HH:mm:ss");

    public Color MessageColor => Level switch
    {
        PatchLogLevel.Debug => Color.FromArgb("#8f9a8d"),
        PatchLogLevel.Warning => Color.FromArgb("#f7b548"),
        PatchLogLevel.Error => Color.FromArgb("#ff7b72"),
        _ => Color.FromArgb("#fff9bf"),
    };

    /// <summary>
    /// Same layout as the log file, for copying.
    /// </summary>
    public override string ToString() => LogFormat.Line(Timestamp, Level, Message);
}

internal static class LogFormat
{
    public static string LevelTag(PatchLogLevel level) => level switch
    {
        PatchLogLevel.Debug => "DEBUG",
        PatchLogLevel.Info => "INFO ",
        PatchLogLevel.Warning => "WARN ",
        PatchLogLevel.Error => "ERROR",
        _ => level.ToString().ToUpperInvariant(),
    };

    /// <summary>
    /// "[2026-12-17 14:03:22.120] [INFO ] message"; continuation lines of multi-line messages (stack traces) are indented.
    /// </summary>
    public static string Line(DateTime timestamp, PatchLogLevel level, string message)
    {
        string prefix = $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{LevelTag(level)}] ";
        string normalized = message.Replace("\r\n", "\n").TrimEnd('\n');
        return prefix + normalized.Replace("\n", "\n" + new string(' ', prefix.Length));
    }
}
