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

    public static Task<bool> TwoAnswerQuestion(string message, string title, string yes, string no)
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (CurrentPage is Page page)
                return await page.DisplayAlertAsync(title, message, yes, no);
            return false;
        });
    }
}
