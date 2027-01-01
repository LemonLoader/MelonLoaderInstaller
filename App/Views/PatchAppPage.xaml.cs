using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class PatchAppPage : ContentPage
{
    private string? _lastWarnedPackage;

    public PatchAppPage()
    {
        InitializeComponent();
        BindingContext = new PatchAppPageViewModel();
        this.WhenShown(OnShown);
    }

    // Tapping a permission's text toggles it too, not just the small checkbox
    private void OnPermissionLabelTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is PatchAppPageViewModel.PermissionChoice choice)
            choice.IsSelected = !choice.IsSelected;
    }

    private async Task OnShown()
    {
        UnityApplicationFinder.Data data = PatchAppPageViewModel.CurrentAppData;
        AppDisplay.BindingContext = data;
        RestoreAPKButton.IsVisible = data.HasBackup;
        PatchAppPageViewModel viewModel = (PatchAppPageViewModel)BindingContext;
        viewModel.RefreshPlugins();
        Task<GamePreset> presetTask = viewModel.LoadPresetAsync();

        if (_lastWarnedPackage == data.PackageName || data.Source == UnityApplicationFinder.Source.None)
            return;
        _lastWarnedPackage = data.PackageName;

#if ANDROID
        if (data.Source == UnityApplicationFinder.Source.PackageManager && !ObbBackup.IsAccessible() && PermissionService.NeedsRestartForObbAccess)
        {
            if (await PopupHelper.TwoAnswerQuestion("The game has to be reinstalled to patch it, which deletes its OBB files (downloaded game data) unless LemonLoader backs them up. LemonLoader has to restart first to be able to do that.", "Restart Required", "Restart Now", "Later"))
                PermissionService.RestartApp();
        }
        else if (data.Source == UnityApplicationFinder.Source.PackageManager)
            await PopupHelper.Alert(ObbBackup.IsAccessible()
                ? "The game has to be reinstalled to patch it. Its OBB files (downloaded game data) will be kept, but save data stored in Android/data can't be backed up from the device and will be lost. Back it up with a PC first if it matters to you."
                : "The game has to be reinstalled to patch it, which deletes its data, including any downloaded game data (OBBs) and saves. This installer can't back these up on this device. Back them up with a PC first if they matter to you.", "Warning");
#endif

        GamePreset preset = await presetTask;
        // Another game can be selected by the time the index has loaded
        if (preset.Warnings.Count > 0 && PatchAppPageViewModel.CurrentAppData.PackageName == data.PackageName)
            await PopupHelper.Alert(string.Join("\n\n", preset.Warnings), "Warning");
    }
}
