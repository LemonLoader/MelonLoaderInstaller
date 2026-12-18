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
    }
}
