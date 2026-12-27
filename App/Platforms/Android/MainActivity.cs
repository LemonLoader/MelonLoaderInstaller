using Android.App;
using Android.Content.PM;
using Android.Runtime;

namespace MelonLoader.Installer.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private static readonly Dictionary<int, TaskCompletionSource<Result>> _pendingResults = [];
    private static int _nextRequestCode = 0x4C00;

    /// <summary>
    /// Starts an activity in the installer's task and completes with its result.
    /// </summary>
    public static Task<Result> StartForResultAsync(Android.Content.Intent intent)
    {
        if (Platform.CurrentActivity is not MainActivity activity)
            throw new InvalidOperationException("The installer isn't in the foreground");

        TaskCompletionSource<Result> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int requestCode = _nextRequestCode++;
        _pendingResults[requestCode] = tcs;
        activity.StartActivityForResult(intent, requestCode);
        return tcs.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (_pendingResults.Remove(requestCode, out var tcs))
            tcs.TrySetResult(resultCode);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        Platform.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        // The permission page refreshes itself from this.
        PermissionService.NotifyMayHaveChanged();
    }

    // Quest keeps the installer resumed while a settings or confirmation window is open, so focus is the only signal.
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
            PermissionService.NotifyMayHaveChanged();
    }
}
