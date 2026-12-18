using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class SelectADBDevicePage : ContentPage
{
    private readonly SelectADBDevicePageViewModel _viewModel = new();

    public SelectADBDevicePage()
    {
        InitializeComponent();
        BindingContext = _viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.RefreshDevices();
    }
}
