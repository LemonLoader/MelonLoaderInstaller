using MelonLoader.Installer.App.ViewModels;

namespace MelonLoader.Installer.App.Views;

public partial class ModTile : Border
{
    public ModTile()
    {
        InitializeComponent();

        Picture.PropertyChanged += (_, e) =>
        {
            // After the loader is done with the native view
            if (e.PropertyName == Image.IsLoadingProperty.PropertyName && !Picture.IsLoading)
                Dispatcher.Dispatch(UpdatePlaceholder);
        };
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        Placeholder.IsVisible = BindingContext is ModItem { Icon: null };
    }

    private void UpdatePlaceholder()
    {
        if (Picture.IsLoading || BindingContext is not ModItem item)
            return;

#if WINDOWS
        bool loaded = Picture.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Image { Source: not null };
#elif ANDROID
        bool loaded = Picture.Handler?.PlatformView is Android.Widget.ImageView { Drawable: not null };
#else
        bool loaded = item.Icon != null;
#endif
        Placeholder.IsVisible = item.Icon == null || !loaded;
    }
}
