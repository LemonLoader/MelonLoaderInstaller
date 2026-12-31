using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class ModSourcesPage : ContentPage
{
    public ModSourcesPage()
    {
        InitializeComponent();
        BindingContext = new ModSourcesViewModel();
    }
}
