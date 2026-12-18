namespace MelonLoader.Installer.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;

        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("Unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };

        AppLog.Info($"Installer {AppInfo.Current.VersionString} starting on {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString} ({DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model})");
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Window window = new(new AppShell());

        // Permissions are granted in system settings screens; re-check whenever the user comes back.
        window.Resumed += (_, _) => PermissionService.NotifyMayHaveChanged();

        return window;
    }
}
