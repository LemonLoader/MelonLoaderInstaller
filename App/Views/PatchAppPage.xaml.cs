using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class PatchAppPage : ContentPage
{
    private string? _lastWarnedPackage;

    public PatchAppPage()
    {
        InitializeComponent();
        BindingContext = new PatchAppPageViewModel();
    }

    protected override async void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);

        UnityApplicationFinder.Data data = PatchAppPageViewModel.CurrentAppData;
        AppDisplay.BindingContext = data;
        RestoreAPKButton.IsVisible = data.HasBackup;

        if (_lastWarnedPackage == data.PackageName || data.Source == UnityApplicationFinder.Source.None)
            return;
        _lastWarnedPackage = data.PackageName;

#if ANDROID
        if (data.Source == UnityApplicationFinder.Source.PackageManager)
            await PopupHelper.Alert("This app may have data which will get deleted during the patching process. This installer does not back up these files, which could result in a non-functional application. Please back up these files before continuing.", "Warning");
#endif

        await PackageWarningManager.Retrieve();
        if (PackageWarningManager.AvailableWarnings.TryGetValue(data.PackageName, out string? warning) && !string.IsNullOrWhiteSpace(warning))
            await PopupHelper.Alert(warning, "Warning");
    }
}
