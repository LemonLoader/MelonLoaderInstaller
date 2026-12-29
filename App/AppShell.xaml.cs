using MelonLoader.Installer.App.Views;

namespace MelonLoader.Installer.App;

public partial class AppShell : Shell
{
    private bool _startupDone;

    public AppShell()
    {
        InitializeComponent();

#if ANDROID
        ADBDevicesTab.IsVisible = false;
#else
        PermissionsTab.IsVisible = false;
        CurrentItem = ADBDevicesTab;
#endif
    }

#if DEBUG && WINDOWS
    /// <summary>
    /// --lemon "command" arguments, run in order. "wait N" pauses N seconds (e.g. for the app list to load).
    /// </summary>
    private static async Task RunCommandLineDebugCommands()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] != "--lemon")
                continue;

            string command = args[++i];
            if (command.StartsWith("wait ", StringComparison.Ordinal) && int.TryParse(command[5..], out int seconds))
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                continue;
            }

            await DebugCommands.Run(command);
        }
    }
#endif

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (_startupDone)
            return;
        _startupDone = true;

        // Not awaited: warnings are optional and must never block or close the app.
        _ = PackageWarningManager.Retrieve();

        // The Android context is ready by the time the shell appears, so this is where the start tab is decided.
        if (!PermissionService.HaveRequired())
            this.GoToTabOnFirst(nameof(PermissionSetupPage));

#if DEBUG && WINDOWS
        _ = RunCommandLineDebugCommands();
#endif
    }
}
