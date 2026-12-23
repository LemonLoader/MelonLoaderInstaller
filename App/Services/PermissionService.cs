namespace MelonLoader.Installer.App.Services;

public enum PermissionKind
{
    /// <summary>Android 11+: "All files access", needed for the shared working directory.</summary>
    AllFilesAccess,
    /// <summary>Android 8-10: classic storage runtime permission, the pre-11 equivalent of all files access.</summary>
    LegacyStorage,
    /// <summary>"Install unknown apps" for this installer.</summary>
    InstallPackages,
}

public readonly record struct PermissionStatusInfo(PermissionKind Kind, bool Granted);

/// <summary>
/// Checks and requests the permissions the installer needs. Everything is decided at runtime from the device's API
/// level (not at compile time), so the same build behaves correctly on every supported Android version.
/// On Windows nothing is required.
/// </summary>
public static class PermissionService
{
    /// <summary>
    /// Raised after a permission may have changed, for example when the user comes back from a settings screen.
    /// </summary>
    public static event Action? PermissionsChanged;

    public static IReadOnlyList<PermissionKind> Required
    {
        get
        {
#if ANDROID
            return OperatingSystem.IsAndroidVersionAtLeast(30)
                ? [PermissionKind.AllFilesAccess, PermissionKind.InstallPackages]
                : [PermissionKind.LegacyStorage, PermissionKind.InstallPackages];
#else
            return [];
#endif
        }
    }

    public static bool HaveRequired() => Required.All(IsGranted);

    private static bool _installAllowedAtStartup;

    /// <summary>
    /// Records the permission state the process started with. Call once at startup.
    /// </summary>
    public static void CaptureStartupState() => _installAllowedAtStartup = IsGranted(PermissionKind.InstallPackages);

    /// <summary>
    /// True when "install unknown apps" was granted after this process started. Android decides the storage view
    /// (including the installer's access to Android/obb) when the process starts, and since Android 12 it no longer
    /// restarts the app when this permission is granted, so OBB access only appears after a restart.
    /// </summary>
    public static bool NeedsRestartForObbAccess
    {
        get
        {
#if ANDROID
            return OperatingSystem.IsAndroidVersionAtLeast(30) && !_installAllowedAtStartup && IsGranted(PermissionKind.InstallPackages);
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// Restarts the installer in a fresh process.
    /// </summary>
    public static void RestartApp()
    {
#if ANDROID
        AppLog.Info("Restarting to apply permission changes");
        Android.Content.Context context = Platform.CurrentActivity ?? Android.App.Application.Context;
        var launch = context.PackageManager!.GetLaunchIntentForPackage(context.PackageName!)!;
        context.StartActivity(Android.Content.Intent.MakeRestartActivityTask(launch.Component));
        Java.Lang.Runtime.GetRuntime()!.Exit(0);
#endif
    }

    public static IEnumerable<PermissionStatusInfo> GetStatuses() => Required.Select(k => new PermissionStatusInfo(k, IsGranted(k)));

    public static bool IsGranted(PermissionKind kind)
    {
#if ANDROID
        try
        {
            return kind switch
            {
                PermissionKind.AllFilesAccess => !OperatingSystem.IsAndroidVersionAtLeast(30) || Android.OS.Environment.IsExternalStorageManager,
                PermissionKind.LegacyStorage => OperatingSystem.IsAndroidVersionAtLeast(30) || IsRuntimePermissionGranted(Android.Manifest.Permission.WriteExternalStorage),
                PermissionKind.InstallPackages => Android.App.Application.Context.PackageManager!.CanRequestPackageInstalls(),
                _ => true,
            };
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to check permission {kind}", ex);
            return false;
        }
#else
        return true;
#endif
    }

    /// <summary>
    /// Starts the request flow for a permission. Settings-based permissions open the system settings screen;
    /// the result is picked up by <see cref="NotifyMayHaveChanged"/> when the app resumes.
    /// </summary>
    public static async Task RequestAsync(PermissionKind kind)
    {
#if ANDROID
        try
        {
            switch (kind)
            {
                case PermissionKind.AllFilesAccess when OperatingSystem.IsAndroidVersionAtLeast(30):
                    OpenSettings(Android.Provider.Settings.ActionManageAppAllFilesAccessPermission, Android.Provider.Settings.ActionManageAllFilesAccessPermission);
                    break;

                case PermissionKind.LegacyStorage:
                    await Permissions.RequestAsync<Permissions.StorageWrite>();
                    NotifyMayHaveChanged();
                    break;

                case PermissionKind.InstallPackages:
                    OpenSettings(Android.Provider.Settings.ActionManageUnknownAppSources, Android.Provider.Settings.ActionSecuritySettings);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to request permission {kind}", ex);
            await PopupHelper.Alert($"Couldn't open the settings for this permission ({ex.Message}). Please grant it manually in the system settings.", "Permission Request Failed");
        }
#else
        await Task.CompletedTask;
#endif
    }

    public static void NotifyMayHaveChanged()
    {
        AppLog.ResetPath();
        PermissionsChanged?.Invoke();
    }

#if ANDROID
    private static bool IsRuntimePermissionGranted(string permission)
    {
        return AndroidX.Core.Content.ContextCompat.CheckSelfPermission(Android.App.Application.Context, permission) == Android.Content.PM.Permission.Granted;
    }

    /// <summary>
    /// Opens the per-app settings page for <paramref name="action"/>, falling back to the general page
    /// (<paramref name="fallbackAction"/>) on devices that don't implement the per-app one.
    /// </summary>
    private static void OpenSettings(string action, string fallbackAction)
    {
        Android.Content.Context context = Platform.CurrentActivity ?? Android.App.Application.Context;
        string packageName = context.PackageName!;

        try
        {
            var intent = new Android.Content.Intent(action, Android.Net.Uri.Parse("package:" + packageName));
            intent.AddFlags(Android.Content.ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch (Android.Content.ActivityNotFoundException)
        {
            AppLog.Warning($"{action} is not available on this device, falling back to {fallbackAction}");
            var intent = new Android.Content.Intent(fallbackAction);
            intent.AddFlags(Android.Content.ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
    }
#endif
}
