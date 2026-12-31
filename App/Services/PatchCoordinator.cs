using MelonLoader.Installer.App.ViewModels;
using MelonLoader.Installer.App.Views;
using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Starts patch/restore sessions: makes sure only one runs at a time, opens the console page, wires the session's
/// logger to it and reports the result.
/// </summary>
public static class PatchCoordinator
{
    public static bool IsBusy { get; private set; }

    /// <summary>
    /// Raised on the UI thread after a session finishes, so app lists can refresh patched/unpatched status.
    /// </summary>
    public static event Action<PatchOutcome>? SessionCompleted;

    public static Task PatchAsync(UnityApplicationFinder.Data data, PatchOptions options) =>
        RunAsync("Patching", "patch", data, UnityApplicationFinder.Status.Patched, (session, token) => session.PatchAsync(options, token));

    public static Task RestoreAsync(UnityApplicationFinder.Data data) =>
        RunAsync("Restoring", "restore", data, UnityApplicationFinder.Status.Unpatched, (session, token) => session.RestoreAsync(token));

    private static async Task RunAsync(string title, string operation, UnityApplicationFinder.Data data, UnityApplicationFinder.Status newStatus, Func<PatchSession, CancellationToken, Task<PatchOutcome>> work)
    {
        if (LeftoverObbRecovery.IsRunning)
        {
            await PopupHelper.Toast("Still putting back OBB files, try again in a moment.");
            return;
        }

        if (IsBusy)
        {
            await PopupHelper.Toast("Already patching or restoring, you cannot work on multiple apps at once.");
            return;
        }

        IsBusy = true;
        PatchOutcome outcome;
        PatchingConsoleViewModel console = new(title);

        try
        {
            await Shell.Current.Navigation.PushAsync(new PatchingConsolePage(console));

            using SessionLogger logger = new(operation, string.IsNullOrEmpty(data.PackageName) ? "LocalFile" : data.PackageName);
            console.Attach(logger);
            // Off the UI thread: on Windows collecting diagnostics queries the device over ADB.
            await Task.Run(() => logger.WriteHeader($"LemonLoader Installer {operation}", Diagnostics.Collect(data).ToList()));

            PatchSession session = new(data, logger);
            session.PhaseChanged += console.SetPhase;

            try
            {
                outcome = await Task.Run(() => work(session, CancellationToken.None));
            }
            catch (PatchStepException ex)
            {
                logger.Error(ex.Message, ex.InnerException ?? ex);
                outcome = PatchOutcome.Failed(ex.Message);
            }
            catch (Exception ex)
            {
                logger.Error("Unexpected error", ex);
                outcome = PatchOutcome.Failed($"Unexpected error: {ex.Message}");
            }

            if (outcome.Success)
                logger.Info(outcome.Message);
            else
                logger.Error(outcome.Message);

            logger.Debug($"Log file: [ {logger.LogPath} ]");
        }
        catch (Exception ex)
        {
            // Failures outside the session itself (navigation, creating the log file).
            AppLog.Error("Failed to run patch session", ex);
            outcome = PatchOutcome.Failed($"Unexpected error: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }

        // The selected app is kept while the app list reloads
        bool installed = outcome.Success && data.Source is UnityApplicationFinder.Source.PackageManager or UnityApplicationFinder.Source.ADB;
        if (installed)
            data.Status = newStatus;

        console.Complete(outcome, offerMods: installed && data.IsPatched);
        SessionCompleted?.Invoke(outcome);
        // Not awaited: the session is over, and callers (including debug automation) shouldn't wait on a dialog.
        _ = PopupHelper.Alert(outcome.Message, outcome.Success ? "Success" : "Failure");
    }
}
