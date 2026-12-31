namespace MelonLoader.Installer.App.Utils;

/// <summary>
/// Segoe icon glyphs. Windows uses the system Segoe MDL2 Assets font (on Windows 10 and 11, same code points),
/// because the embedded Segoe Fluent font doesn't load in the unpackaged exe and Windows 10 doesn't have it.
/// </summary>
public enum AppIcon
{
    Apps = 0xED35,
    Permissions = 0xE8D7,
    MobileTablet = 0xE8CC,
    Package = 0xE7B8,
    SDCard = 0xE7F1,
    Refresh = 0xE72C,
    Puzzle = 0xEA86,
    Back = 0xE72B,
    Delete = 0xE74D,
    OpenFile = 0xE8E5,
    Sort = 0xE8CB,
}

[ContentProperty(nameof(Glyph))]
public class IconExtension : IMarkupExtension
{
    // Alias registered by UseSegoeFluentMauiIcons()
    private const string EmbeddedFont = "SegoeFluentIcons";
    private const string WindowsFont = "Segoe MDL2 Assets";

    public static string FontFamily => DeviceInfo.Platform == DevicePlatform.WinUI ? WindowsFont : EmbeddedFont;

    public AppIcon Glyph { get; set; }
    public Color? Color { get; set; }
    public double Size { get; set; }

    public object ProvideValue(IServiceProvider serviceProvider)
    {
        string glyph = char.ConvertFromUtf32((int)Glyph);

        // Button.Text: the button renders the glyph itself
        if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget { TargetObject: Button button })
        {
            button.FontFamily = FontFamily;
            if (Size > 0)
                button.FontSize = Size;
            if (Color != null)
                button.TextColor = Color;
            return glyph;
        }

        FontImageSource source = new() { Glyph = glyph, FontFamily = FontFamily };
        if (Size > 0)
            source.Size = Size;
        if (Color != null)
            source.Color = Color;
        return source;
    }
}
