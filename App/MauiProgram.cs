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

#if WINDOWS
        // WinUI reserves 120px for a CheckBox label MAUI never shows
        Microsoft.Maui.Handlers.CheckBoxHandler.Mapper.AppendToMapping("NoLabelSpace", (handler, _) =>
        {
            handler.PlatformView.MinWidth = 0;
            handler.PlatformView.Padding = new Microsoft.UI.Xaml.Thickness(0);
        });
        SharpImages.Enable();
#endif

        // Tabs are declared in AppShell.xaml; the patching console is pushed directly by PatchCoordinator.
        return builder.Build();
    }
}
