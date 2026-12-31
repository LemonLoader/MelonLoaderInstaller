using MelonLoader.Installer.Core;

#if ANDROID
using Android.Content;
using Android.Content.PM;
using MelonLoader.Installer.App.Platforms.Android;
#endif

namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Replaces an installed app with the APKs in a directory. Uses PackageInstaller on Android and ADB on Windows.
/// </summary>
public sealed class APKInstaller(UnityApplicationFinder.Data data, IPatchLogger logger)
{
    private const int MaxAttempts = 3;

    /// <summary>
    /// How long to wait for the system installer to report back. Generous, since it includes the user reading
    /// the confirmation dialog, but bounded so a missing callback can't hang the patch forever.
    /// </summary>
    private static readonly TimeSpan ResultTimeout = TimeSpan.FromMinutes(5);

    private readonly UnityApplicationFinder.Data _data = data;
    private readonly IPatchLogger _logger = logger;

    /// <param name="asUpdate">
    /// Install over the existing copy, keeping its data; only works when both are signed with the same key. Otherwise
    /// the existing copy is uninstalled first.
    /// </param>
    public async Task<bool> ReinstallAsync(string apkDirectory, bool asUpdate = false, CancellationToken cancellationToken = default)
    {
        string[] apks = Directory.GetFiles(apkDirectory, "*.apk");
        if (apks.Length == 0)
        {
            _logger.Error($"No APKs found in [ {apkDirectory} ]");
            return false;
        }

        _logger.Debug($"Installing {apks.Length} APK(s): {string.Join(", ", apks.Select(Path.GetFileName))}");

        if (!asUpdate && !await UninstallAsync(cancellationToken))
            return false;

        return await InstallAsync(apks, asUpdate, cancellationToken);
    }

#if ANDROID
    private static Context Context => Platform.CurrentActivity ?? Android.App.Application.Context;

    private bool IsPackageInstalled()
    {
        try
        {
            Context.PackageManager!.GetPackageInfo(_data.PackageName, 0);
            return true;
        }
        catch (PackageManager.NameNotFoundException)
        {
            return false;
        }
    }

    private static bool IsMainUser => ((Android.OS.UserManager)Context.GetSystemService(Context.UserService)!).IsSystemUser;

    /// <summary>
    /// Copies on other accounts keep the original signature and block the patched install, and apps can't see them.
    /// The main account can remove every copy through the system's "uninstall for all users" screen.
    /// </summary>
    private async Task<PackageInstallResult> UninstallForAllUsers(CancellationToken cancellationToken)
    {
        _logger.Info("If other accounts on this device have the app, it is removed (with its data) for them too");

        // Deprecated in favour of PackageInstaller.uninstall, which can't remove other accounts' copies
#pragma warning disable CA1422
        Intent intent = new(Intent.ActionUninstallPackage, Android.Net.Uri.Parse("package:" + _data.PackageName));
#pragma warning restore CA1422
        intent.PutExtra("android.intent.extra.UNINSTALL_ALL_USERS", true); // Intent.EXTRA_UNINSTALL_ALL_USERS (hidden)
        intent.PutExtra(Intent.ExtraReturnResult, true);

        try
        {
            Android.App.Result result = await MainThread.InvokeOnMainThreadAsync(() => MainActivity.StartForResultAsync(intent)).WaitAsync(ResultTimeout, cancellationToken);
            return new(result == Android.App.Result.Ok ? PackageInstallStatus.Success : PackageInstallStatus.FailureAborted, null);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            return new(PackageInstallStatus.Failure, ex.Message);
        }
    }

    private async Task<bool> UninstallAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; IsPackageInstalled(); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _logger.Info("Uninstalling the installed copy, please confirm on the device");

            PackageInstallResult result;
            if (IsMainUser)
            {
                result = await UninstallForAllUsers(cancellationToken);
            }
            else
            {
                var (sender, resultTask) = PackageInstallerResultReceiver.CreateCallback(Context);
                Context.PackageManager!.PackageInstaller.Uninstall(_data.PackageName, sender);
                result = await WaitForResult(resultTask, cancellationToken);
            }

            if (await WaitForInstalledState(false))
            {
                _logger.Info("Uninstall successful");
                return true;
            }

            _logger.Warning($"Uninstall did not complete (attempt {attempt}/{MaxAttempts}): {result}");
            if (!await AskRetry(attempt, "The installed copy of the app was not uninstalled. It has to be removed before the new version can be installed."))
                return false;
        }

        return true;
    }

    private async Task<bool> InstallAsync(string[] apks, bool asUpdate, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _logger.Info("Installing, please confirm on the device");

            PackageInstallResult result;
            try
            {
                result = await CommitInstallSession(apks, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error("Failed to start the installation", ex);
                result = new(PackageInstallStatus.Failure, ex.Message);
            }

            if (result.Succeeded && await WaitForInstalledState(true))
            {
                _logger.Info("Install successful");
                return true;
            }

            _logger.Warning($"Install did not complete (attempt {attempt}/{MaxAttempts}): {result}");
            if (result.Status == PackageInstallStatus.FailureConflict && !asUpdate && !IsMainUser)
            {
                _logger.Error("The app is probably still installed on another account on this device. Patch it from the device's main account, or with LemonLoader on a PC.");
                return false;
            }

            if (!await AskRetry(attempt, $"Installing the app failed ({DescribeInstallFailure(result)})."))
                return false;
        }
    }

    private static async Task<PackageInstallResult> CommitInstallSession(string[] apks, CancellationToken cancellationToken)
    {
        PackageInstaller packageInstaller = Context.PackageManager!.PackageInstaller;

        PackageInstaller.SessionParams param = new(PackageInstallMode.FullInstall);
        param.SetInstallReason(PackageInstallReason.User);

        int sessionId = packageInstaller.CreateSession(param);
        using PackageInstaller.Session session = packageInstaller.OpenSession(sessionId);

        try
        {
            for (int i = 0; i < apks.Length; i++)
            {
                await using FileStream apkStream = File.OpenRead(apks[i]);
                await using Stream outStream = session.OpenWrite($"{i + 1}_{Path.GetFileName(apks[i])}", 0, apkStream.Length);
                await apkStream.CopyToAsync(outStream, cancellationToken);
                await outStream.FlushAsync(cancellationToken);
                session.Fsync(outStream);
            }

            var (sender, resultTask) = PackageInstallerResultReceiver.CreateCallback(Context);
            session.Commit(sender);
            return await WaitForResult(resultTask, cancellationToken);
        }
        catch
        {
            session.Abandon();
            throw;
        }
    }

    private static async Task<PackageInstallResult> WaitForResult(Task<PackageInstallResult> resultTask, CancellationToken cancellationToken)
    {
        try
        {
            return await resultTask.WaitAsync(ResultTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return new(PackageInstallStatus.Failure, $"No response from the system installer after {ResultTimeout.TotalMinutes:0} minutes");
        }
    }

    private static string DescribeInstallFailure(PackageInstallResult result) => result.Status switch
    {
        PackageInstallStatus.FailureAborted => "it was cancelled",
        PackageInstallStatus.FailureStorage => "not enough storage space",
        PackageInstallStatus.FailureIncompatible => "the app is incompatible with this device",
        PackageInstallStatus.FailureConflict => "it conflicts with an installed package",
        PackageInstallStatus.FailureBlocked => "installation was blocked by the system",
        PackageInstallStatus.FailureInvalid => "the APK is invalid",
        _ => result.Message ?? result.Status.ToString(),
    };

    /// <summary>
    /// The package manager can lag slightly behind the status callback.
    /// </summary>
    private async Task<bool> WaitForInstalledState(bool installed)
    {
        for (int i = 0; i < 10; i++)
        {
            if (IsPackageInstalled() == installed)
                return true;
            await Task.Delay(300);
        }

        return IsPackageInstalled() == installed;
    }
#else
    private IReadOnlyList<int> _usersBefore = [];

    private async Task<bool> UninstallAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_data.PackageName))
            return true;

        _usersBefore = await ADBManager.GetUsersWithPackage(_data.PackageName);
        if (_usersBefore.Count == 0)
            return true;

        _logger.Info("Uninstalling the installed copy");
        try
        {
            await ADBManager.UninstallPackage(_data.PackageName, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error("Uninstall failed", ex);
            return false;
        }

        _logger.Info("Uninstall successful");
        return true;
    }

    private async Task<bool> InstallAsync(string[] apks, bool asUpdate, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            _logger.Info("Installing over ADB, please wait");
            try
            {
                if (asUpdate && _usersBefore.Count == 0 && !string.IsNullOrEmpty(_data.PackageName))
                    _usersBefore = await ADBManager.GetUsersWithPackage(_data.PackageName);

                await ADBManager.InstallAPKs(apks, asUpdate, cancellationToken);
                _logger.Info("Install successful");
                await RemoveFromNewUsers();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error($"Install failed (attempt {attempt}/{MaxAttempts})", ex);
                if (!await AskRetry(attempt, $"Installing the app failed ({ex.Message})."))
                    return false;
            }
        }
    }

    // adb install adds the app for every account; take it back off the ones that didn't have it
    private async Task RemoveFromNewUsers()
    {
        if (_usersBefore.Count == 0)
            return;

        foreach (int user in (await ADBManager.GetUsersWithPackage(_data.PackageName)).Except(_usersBefore))
        {
            _logger.Debug($"Removing the app from user {user}, which didn't have it before");
            await ADBManager.UninstallForUser(_data.PackageName, user);
        }
    }
#endif

    private async Task<bool> AskRetry(int attempt, string problem)
    {
        if (attempt >= MaxAttempts)
        {
            _logger.Error("Giving up after repeated failures.");
            return false;
        }

        bool retry = await PopupHelper.TwoAnswerQuestion($"{problem}\n\nTry again?", "Installation Problem", "Try Again", "Cancel");
        if (!retry)
            _logger.Warning("Cancelled by the user.");
        return retry;
    }
}
