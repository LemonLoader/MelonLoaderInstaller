using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class PatchingConsolePage : ContentPage
{
    private readonly PatchingConsoleViewModel _viewModel;

    public PatchingConsolePage(PatchingConsoleViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;

#if WINDOWS
        ShareLabel.Text = "Open log folder";
#endif
    }

    // Leaving mid-patch would orphan the session (and possibly the half-installed app), so block back until done.
    protected override bool OnBackButtonPressed() => _viewModel.IsRunning || base.OnBackButtonPressed();
}
