using CommunityToolkit.Maui.Core;

namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Alerts, questions and toasts. Safe to call from any thread: everything is marshalled to the UI thread.
/// </summary>
public static class PopupHelper
{
    private static Page? CurrentPage => Application.Current?.Windows.FirstOrDefault()?.Page;

    /// <summary>
    /// Shows a short, non-blocking message. Uses a toast on Android and an alert on Windows,
    /// where toasts are easy to miss.
    /// </summary>
    public static Task Toast(string message, ToastDuration duration = ToastDuration.Long, string title = "")
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
#if ANDROID
            await CommunityToolkit.Maui.Alerts.Toast.Make(message, duration).Show();
#else
            if (CurrentPage is Page page)
                await page.DisplayAlertAsync(title, message, "OK");
#endif
        });
    }

    public static Task Alert(string message, string title, string cancel = "OK")
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (CurrentPage is Page page)
                await page.DisplayAlertAsync(title, message, cancel);
        });
    }

    /// <summary>
    /// Lets the user pick one of <paramref name="options"/>. Returns its index, or -1 if cancelled.
    /// </summary>
    public static Task<int> Choose(string title, IReadOnlyList<string> options, string cancel = "Cancel")
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (CurrentPage is not Page page)
                return -1;

            string? choice = await page.DisplayActionSheetAsync(title, cancel, null, options.ToArray());
            return choice == null || choice == cancel ? -1 : options.ToList().IndexOf(choice);
        });
    }

    /// <summary>
    /// Asks for a line of text. Null if cancelled.
    /// </summary>
    public static Task<string?> Ask(string message, string title, string initialValue = "")
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
            CurrentPage is Page page ? await page.DisplayPromptAsync(title, message, initialValue: initialValue) : null);
    }

    public static Task<bool> TwoAnswerQuestion(string message, string title, string yes, string no)
    {
#if DEBUG
        if (DebugHooks.AutoAnswer is bool answer)
        {
            AppLog.Info($"[debug] auto-answered '{title}' with {(answer ? yes : no)}: {message}");
            return Task.FromResult(answer);
        }
#endif
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (CurrentPage is Page page)
                return await page.DisplayAlertAsync(title, message, yes, no);
            return false;
        });
    }
}
