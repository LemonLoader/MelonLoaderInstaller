using CommunityToolkit.Maui;
using MauiIcons.SegoeFluent;

namespace MelonLoader.Installer.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseSegoeFluentMauiIcons()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("Inter-Regular.ttf", "InterRegular");
                fonts.AddFont("Inter-SemiBold.ttf", "InterSemiBold");
            });

        // Tabs are declared in AppShell.xaml; the patching console is pushed directly by PatchCoordinator.
        return builder.Build();
    }
}
