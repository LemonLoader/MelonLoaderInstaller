using Android.Content;

namespace MelonLoader.Installer.App;

public static class ActivityLauncher
{
    /// <summary>
    /// Starts <paramref name="intent"/> in the installer's own task when possible. A new task opens a separate
    /// window on Quest, which pushes the installer aside and never resumes it when closed.
    /// </summary>
    public static void Start(Intent intent)
    {
        if (Platform.CurrentActivity is { IsFinishing: false } activity)
        {
            activity.StartActivity(intent);
            return;
        }

        intent.AddFlags(ActivityFlags.NewTask);
        Android.App.Application.Context.StartActivity(intent);
    }
}
