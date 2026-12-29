using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class PermissionSetupPage : ContentPage
{
    private readonly PermissionSetupPageViewModel _viewModel = new();

    public PermissionSetupPage()
    {
        InitializeComponent();
        BindingContext = _viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Refresh();
    }
}
