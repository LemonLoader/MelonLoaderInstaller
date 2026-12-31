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

        // The same background as the tabs and pages below it
        Microsoft.Maui.Handlers.WindowHandler.Mapper.AppendToMapping("TitleBarColor", (handler, _) =>
        {
            if (handler.VirtualView is Window window)
                window.TitleBar ??= new TitleBar { BackgroundColor = Color.FromArgb("#161613"), ForegroundColor = Color.FromArgb("#a4b0a2"), HeightRequest = 32 };
        });
#endif

#if ANDROID
        // Text boxes are drawn by the Border around them
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) =>
            handler.PlatformView.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent));
#endif

        // Tabs are declared in AppShell.xaml; the patching console is pushed directly by PatchCoordinator.
        return builder.Build();
    }
}
