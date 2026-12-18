using Android.App;
using Android.Content;
using Android.Content.PM;
using System.Collections.Concurrent;

namespace MelonLoader.Installer.App.Platforms.Android;

public readonly record struct PackageInstallResult(PackageInstallStatus Status, string? Message)
{
    public bool Succeeded => Status == PackageInstallStatus.Success;

    public override string ToString() => string.IsNullOrWhiteSpace(Message) ? Status.ToString() : $"{Status}: {Message}";
}

/// <summary>
/// Receives PackageInstaller status callbacks for installs and uninstalls started by <see cref="Utils.APKInstaller"/>.
/// Not exported: only the system, through our own PendingIntent, can deliver to it. (The old exported service let
/// any app fake an install result or make the installer launch an arbitrary activity.)
/// </summary>
[BroadcastReceiver(Exported = false)]
public class PackageInstallerResultReceiver : BroadcastReceiver
{
    private const string RequestIdExtra = "com.lavagang.melonloader.installer.REQUEST_ID";

    private static readonly ConcurrentDictionary<int, TaskCompletionSource<PackageInstallResult>> _pending = new();
    private static int _nextRequestId = 1000;

    /// <summary>
    /// Creates the callback for one install/uninstall and the task that completes when it finishes.
    /// </summary>
    public static (IntentSender Sender, Task<PackageInstallResult> Result) CreateCallback(Context context)
    {
        int requestId = Interlocked.Increment(ref _nextRequestId);
        TaskCompletionSource<PackageInstallResult> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = tcs;

        Intent intent = new(context, typeof(PackageInstallerResultReceiver));
        intent.PutExtra(RequestIdExtra, requestId);

        // The installer fills in the status extras, so the PendingIntent has to be mutable on Android 12+.
        PendingIntentFlags flags = PendingIntentFlags.UpdateCurrent;
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
            flags |= PendingIntentFlags.Mutable;

        PendingIntent pending = PendingIntent.GetBroadcast(context, requestId, intent, flags)!;
        return (pending.IntentSender, tcs.Task);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null)
            return;

        int requestId = intent.GetIntExtra(RequestIdExtra, -1);
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        string? message = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage);

        if (status == PackageInstallStatus.PendingUserAction)
        {
            Intent? confirmation = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent)))
#pragma warning disable CA1422 // the typed overload above is used where available
                : (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent);
#pragma warning restore CA1422

            if (confirmation == null)
            {
                Complete(requestId, new(PackageInstallStatus.Failure, "The system asked for confirmation but provided no confirmation screen."));
                return;
            }

            try
            {
                confirmation.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(confirmation);
            }
            catch (Exception ex)
            {
                Complete(requestId, new(PackageInstallStatus.Failure, $"Could not show the confirmation screen: {ex.Message}"));
            }

            // The final status arrives in a later broadcast once the user responds.
            return;
        }

        Complete(requestId, new(status, message));
    }

    private static void Complete(int requestId, PackageInstallResult result)
    {
        if (_pending.TryRemove(requestId, out var tcs))
            tcs.TrySetResult(result);
        else
            AppLog.Warning($"Package installer result for unknown request {requestId}: {result}");
    }
}
