using MelonLoader.Installer.App.Utils;
using System.Runtime.InteropServices;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Environment details written at the top of every log so a log file is useful on its own.
/// </summary>
public static class Diagnostics
{
    public static IEnumerable<KeyValuePair<string, string>> Collect(UnityApplicationFinder.Data? target = null)
    {
        var details = new List<KeyValuePair<string, string>>
        {
            new("Installer version", $"{AppInfo.Current.VersionString} (build {AppInfo.Current.BuildString})"),
            new("Host", $"{DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}"),
            new("Host device", $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}"),
            new("Host architecture", RuntimeInformation.ProcessArchitecture.ToString()),
            new(".NET", RuntimeInformation.FrameworkDescription),
            new("Time (UTC)", DateTime.UtcNow.ToString("u")),
        };

#if ANDROID
        details.Add(new("Android API level", ((int)Android.OS.Build.VERSION.SdkInt).ToString()));
        details.Add(new("Supported ABIs", string.Join(", ", Android.OS.Build.SupportedAbis ?? [])));
        details.Add(new("OBB access", ObbBackup.IsAccessible() ? "yes" : "no"));
        foreach (PermissionStatusInfo permission in PermissionService.GetStatuses())
            details.Add(new($"Permission: {permission.Kind}", permission.Granted ? "granted" : "MISSING"));
#else
        details.Add(new("ADB device", ADBManager.DescribePrimaryDevice()));
#endif

        if (target != null)
        {
            details.Add(new("Target app", target.AppName));
            details.Add(new("Target package", string.IsNullOrEmpty(target.PackageName) ? "(local file)" : target.PackageName));
            details.Add(new("Target status", target.Status.ToString()));
            details.Add(new("Target source", target.Source.ToString()));
            details.Add(new("Target APKs", string.Join(", ", target.APKPaths.Select(Path.GetFileName))));
        }

        details.Add(new("Plugins", Core.Plugin.Loaded.Count == 0 ? "none" : string.Join(", ", Core.Plugin.Loaded.Select(p => p.Name))));

        return details;
    }
}
