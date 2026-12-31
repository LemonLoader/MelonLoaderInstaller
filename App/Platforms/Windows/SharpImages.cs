using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Media.Imaging;
using WinImage = Microsoft.UI.Xaml.Controls.Image;

namespace MelonLoader.Installer.App;

/// <summary>
/// Decodes images at the size they're shown. MAUI decodes them at full size and WinUI then shrinks them without
/// smoothing, which makes icons look jagged. Applies to images with a WidthRequest.
/// </summary>
internal static class SharpImages
{
    public static void Enable()
    {
        ImageHandler.Mapper.AppendToMapping("SharpImages", (handler, _) =>
        {
            // Mappings can run again for the same view
            if (handler.PlatformView.Tag != null)
                return;
            handler.PlatformView.Tag = nameof(SharpImages);
            handler.PlatformView.RegisterPropertyChangedCallback(WinImage.SourceProperty, async (_, _) => await Sharpen(handler));
        });
    }

    private static async Task Sharpen(IImageHandler handler)
    {
        if (handler.VirtualView is not Image { WidthRequest: > 0 } image || handler.PlatformView.Source is not BitmapImage { DecodePixelWidth: 0 } original)
            return;

        try
        {
            BitmapImage sharp = new() { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)image.WidthRequest };
            ImageSource? source = image.Source;
            // Remote images are streams too
            if (source is not IStreamImageSource streams || await streams.GetStreamAsync() is not Stream stream)
                return;
            using (stream)
            using (MemoryStream copy = new()) // decoding needs to seek
            {
                await stream.CopyToAsync(copy);
                copy.Position = 0;
                await sharp.SetSourceAsync(copy.AsRandomAccessStream());
            }

            // The view can have moved on to another image meanwhile
            if (image.Source == source && handler.VirtualView == image && ReferenceEquals(handler.PlatformView.Source, original))
                handler.PlatformView.Source = sharp;
        }
        catch (Exception ex)
        {
            AppLog.Warning($"Couldn't resize an image: {ex.Message}"); // the original is still there
        }
    }
}
