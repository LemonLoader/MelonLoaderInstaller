using MelonLoader.Installer.Core.Images;
using QuestPatcher.Axml;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace MelonLoader.Installer.Core.PatchSteps;

/// <summary>
/// Quest only: puts a small lemon in the corner of the game's OS loading splash. A game without a splash gets one made
/// from its launcher icon (the icon itself is left alone). A game with neither is left alone.
/// </summary>
internal class AddVrSplash : SyncPatchStep
{
    public override string Name => "Add lemon to VR splash";

    private const string SplashEntry = "assets/vr_splash.png";
    /// <summary>
    /// The game's own splash, kept so repatching badges the original instead of badging the badge.
    /// </summary>
    private const string OriginalSplashEntry = "assets/lemon_vr_splash_original.png";
    private const string MarkerKeyword = "LemonLoader";
    private const string FromIcon = "icon", FromSplash = "splash";

    protected override bool Run(Patcher patcher)
    {
        string apkPath = patcher.Info.OutputBaseApkPath;

        bool isQuest = false, stereo = false;
        object? iconValue = null;
        AndroidManifest.Edit(apkPath, manifest =>
        {
            isQuest = manifest.IsQuestVrApp;
            stereo = manifest.GetMetaData("com.oculus.ossplash.type") as string == "stereo";
            iconValue = AndroidManifest.GetAttribute(manifest.Application, "icon");
        });
        if (!isQuest)
            return true;

        RgbaImage badge = Png.Decode(ReadEmbedded("lemon_badge.png"));

        using (FileStream zipStream = new(apkPath, FileMode.Open))
        using (ZipArchive apk = new(zipStream, ZipArchiveMode.Update))
        {
            byte[]? splash = ReadEntry(apk, OriginalSplashEntry);
            if (splash == null && ReadEntry(apk, SplashEntry) is byte[] current)
            {
                // Ours from an earlier patch: one made from the icon is made again, a game's splash would have its original saved
                if (!Png.IsPng(current) || Png.ReadText(current, MarkerKeyword) == null)
                {
                    splash = current;
                    WriteEntry(apk, OriginalSplashEntry, current);
                }
            }

            if (splash != null)
            {
                RgbaImage image;
                try
                {
                    image = Png.Decode(splash);
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
                {
                    patcher.Logger.Warning($"Couldn't read the game's VR splash, leaving it as it is: {ex.Message}");
                    return true;
                }

                // A stereo splash is side by side, one half per eye
                if (stereo && image.Width >= image.Height * 2 - 1)
                {
                    int half = image.Width / 2;
                    RgbaImage left = image.Crop(0, 0, half, image.Height), right = image.Crop(half, 0, image.Width - half, image.Height);
                    AddBadge(left, badge);
                    AddBadge(right, badge);
                    image.DrawOver(left, 0, 0);
                    image.DrawOver(right, half, 0);
                }
                else
                {
                    AddBadge(image, badge);
                }

                WriteEntry(apk, SplashEntry, Png.Encode(image, new Dictionary<string, string> { [MarkerKeyword] = FromSplash }));
                patcher.Logger.Info("Added a lemon to the game's VR splash");
                return true;
            }
        }

        RgbaImage? icon = FindIcon(patcher, iconValue);
        if (icon == null)
        {
            patcher.Logger.Info("The game has no VR splash or readable icon, so its splash is left alone");
            return true;
        }

        RgbaImage generated = MakeSplashFromIcon(icon, badge);
        using (FileStream zipStream = new(apkPath, FileMode.Open))
        using (ZipArchive apk = new(zipStream, ZipArchiveMode.Update))
            WriteEntry(apk, SplashEntry, Png.Encode(generated, new Dictionary<string, string> { [MarkerKeyword] = FromIcon }));

        AndroidManifest.Edit(apkPath, manifest =>
        {
            foreach (AxmlElement old in manifest.Application.Children
                .Where(c => c.Name == "meta-data" && AndroidManifest.GetAttribute(c, "name") is string n && n.StartsWith("com.oculus.ossplash", StringComparison.Ordinal))
                .ToArray())
                manifest.Application.Children.Remove(old);

            // VrShell reads ossplash with getBoolean, so it has to be a boolean value
            manifest.SetMetaData("com.oculus.ossplash", true);
            manifest.SetMetaData("com.oculus.ossplash.type", "mono");
            // With the default black background the logo isn't shown on current Horizon OS
            manifest.SetMetaData("com.oculus.ossplash.background", "passthrough-contextual");
        });

        patcher.Logger.Info("Added a VR splash made from the game's icon");
        return true;
    }

    /// <summary>
    /// The icon centred on a transparent 1024x1024 canvas, with the badge on its corner.
    /// </summary>
    private static RgbaImage MakeSplashFromIcon(RgbaImage icon, RgbaImage badge)
    {
        const int size = 1024, iconSize = 512;
        var bounds = icon.VisibleBounds();
        RgbaImage trimmed = icon.Crop(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        float scale = (float)iconSize / Math.Max(trimmed.Width, trimmed.Height);
        RgbaImage scaled = trimmed.Resize(Math.Max(1, (int)(trimmed.Width * scale)), Math.Max(1, (int)(trimmed.Height * scale)));

        RgbaImage canvas = new(size, size);
        canvas.DrawOver(scaled, (size - scaled.Width) / 2, (size - scaled.Height) / 2);
        AddBadge(canvas, badge);
        return canvas;
    }

    /// <summary>
    /// Draws the badge over the bottom-right corner of the image's visible content.
    /// </summary>
    private static void AddBadge(RgbaImage image, RgbaImage badge)
    {
        var bounds = image.VisibleBounds();
        int shortest = Math.Min(bounds.Width, bounds.Height);
        int size = Math.Clamp((int)(shortest * 0.38f), 24, Math.Min(image.Width, image.Height) / 2);

        float scale = (float)size / Math.Max(badge.Width, badge.Height);
        RgbaImage scaled = badge.Resize(Math.Max(1, (int)(badge.Width * scale)), Math.Max(1, (int)(badge.Height * scale)));

        // Hangs a little past the corner, like an app badge, but stays inside the image
        int overhang = scaled.Width / 6;
        int left = Math.Clamp(bounds.X + bounds.Width - scaled.Width + overhang, 0, image.Width - scaled.Width);
        int top = Math.Clamp(bounds.Y + bounds.Height - scaled.Height + overhang, 0, image.Height - scaled.Height);
        image.DrawOver(scaled, left, top);
    }

    /// <summary>
    /// The largest PNG version of the launcher icon, from the base APK or its splits, or null.
    /// </summary>
    private static RgbaImage? FindIcon(Patcher patcher, object? iconValue)
    {
        if (iconValue is not WrappedValue { Type: WrappedValueType.Reference, ReferenceId: not 0 } reference)
            return null;

        IEnumerable<string> apks = new[] { patcher.Info.OutputBaseApkPath, patcher.Info.OutputLibApkPath }
            .Concat(patcher.Info.OutputExtraApkPaths ?? [])
            .OfType<string>()
            .Where(File.Exists);

        RgbaImage? best = null;
        foreach (string apkPath in apks)
        {
            try
            {
                using ZipArchive apk = ZipFile.OpenRead(apkPath);
                if (ReadEntry(apk, "resources.arsc") is not byte[] arsc)
                    continue;

                foreach (string file in new ResourceTable(arsc).FindFiles(reference.ReferenceId))
                {
                    if (!file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || ReadEntry(apk, file) is not byte[] data || !Png.IsPng(data))
                        continue;

                    RgbaImage image = Png.Decode(data);
                    if (best == null || image.Width * image.Height > best.Width * best.Height)
                        best = image;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException)
            {
                patcher.Logger.Debug($"Couldn't read the icon from [ {Path.GetFileName(apkPath)} ]: {ex.Message}");
            }
        }

        return best;
    }

    private static byte[]? ReadEntry(ZipArchive apk, string name)
    {
        ZipArchiveEntry? entry = apk.GetEntry(name);
        if (entry == null)
            return null;
        using Stream stream = entry.Open();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static void WriteEntry(ZipArchive apk, string name, byte[] data)
    {
        apk.GetEntry(name)?.Delete();
        using Stream stream = apk.CreateEntry(name, CompressionLevel.NoCompression).Open();
        stream.Write(data);
    }

    private static byte[] ReadEmbedded(string name)
    {
        using Stream stream = typeof(AddVrSplash).Assembly.GetManifestResourceStream("MelonLoader.Installer.Core.Embedded." + name)
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
