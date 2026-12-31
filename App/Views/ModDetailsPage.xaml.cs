using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class ModDetailsPage : ContentPage
{
    private readonly ModDetailsViewModel _viewModel;

    public ModDetailsPage(string id)
    {
        InitializeComponent();
        BindingContext = _viewModel = new ModDetailsViewModel(id);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Attach();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.Detach();
    }
}
