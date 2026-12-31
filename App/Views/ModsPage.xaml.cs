using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class ModsPage : ContentPage
{
    public ModsPage()
    {
        InitializeComponent();
        ModsPageViewModel viewModel = new();
        BindingContext = viewModel;
        this.WhenShown(viewModel.OnShownAsync);
    }
}
