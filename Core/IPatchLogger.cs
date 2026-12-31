namespace MelonLoader.Installer.Core;

public enum PatchLogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>
/// Receives log output from the patcher, its steps and plugins.
/// Hosts (the MAUI app, a web front end, a CLI) decide where it goes.
/// </summary>
public interface IPatchLogger
{
    /// <summary>
    /// Logs an informational message. Kept as the one required member so existing loggers and plugins keep working.
    /// </summary>
    void Log(string message);

    /// <summary>
    /// Logs a message with a severity. Implement this to keep the level; the default forwards to <see cref="Log(string)"/>.
    /// </summary>
    void Log(PatchLogLevel level, string message) => Log(level == PatchLogLevel.Info ? message : $"[{level.ToString().ToUpperInvariant()}] {message}");
}

public static class PatchLoggerExtensions
{
    public static void Debug(this IPatchLogger logger, string message) => logger.Log(PatchLogLevel.Debug, message);
    public static void Info(this IPatchLogger logger, string message) => logger.Log(PatchLogLevel.Info, message);
    public static void Warning(this IPatchLogger logger, string message) => logger.Log(PatchLogLevel.Warning, message);
    public static void Error(this IPatchLogger logger, string message) => logger.Log(PatchLogLevel.Error, message);
    public static void Error(this IPatchLogger logger, string message, System.Exception exception) => logger.Log(PatchLogLevel.Error, $"{message}\n{exception}");
}
