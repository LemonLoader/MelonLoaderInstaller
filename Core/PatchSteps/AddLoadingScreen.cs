using QuestPatcher.Axml;
using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core.PatchSteps;

/// <summary>
/// Adds the loader's loading screen: its dex for every game, and on Quest the 2D panel activity it opens while loading.
/// </summary>
internal class AddLoadingScreen : SyncPatchStep
{
    public override string Name => "Add loading screen";

    public const string DexMarkerClass = "Lcom/lemonloader/LoadingScreen;";
    public const string PanelActivity = "com.lemonloader.LoadingScreenActivity";
    private const string VrModeKey = "com.samsung.android.vr.application.mode";

    protected override bool Run(Patcher patcher)
    {
        string dexPath = Path.Combine(patcher.Info.LemonDataDirectory, "MelonLoader", "Dependencies", "LoadingScreen", "LoadingScreen.dex");
        if (!File.Exists(dexPath))
        {
            patcher.Logger.Info("This MelonLoader build has no loading screen");
            return true;
        }

        // Replaces the copy from an earlier patch: Android would use the first definition of the class it finds
        string name = ApkDex.Add(patcher.Info.OutputBaseApkPath, File.ReadAllBytes(dexPath), DexMarkerClass);
        patcher.Logger.Info($"Installed the loading screen as {name}");

        AndroidManifest.Edit(patcher.Info.OutputBaseApkPath, manifest =>
        {
            if (!manifest.IsQuestVrApp)
                return;

            // Its own task, so the panel opens beside the immersive activity instead of replacing it
            manifest.AddActivity(PanelActivity, exported: false,
                ("taskAffinity", manifest.PackageName + ".lemonloading"),
                ("excludeFromRecents", true));
            patcher.Logger.Debug($"Declared {PanelActivity}");

            MoveVrModeToActivities(manifest, patcher.Logger);
        });

        return true;
    }

    /// <summary>
    /// With the VR mode set on the application (Unity sets vr_only), Horizon OS treats every activity as immersive, so
    /// the panel never shows and the game is paused. On the VR activities it keeps them immersive and leaves the panel 2D.
    /// </summary>
    private static void MoveVrModeToActivities(AndroidManifest manifest, IPatchLogger logger)
    {
        AxmlElement? appLevel = manifest.Application.Children.FirstOrDefault(c => c.Name == "meta-data" && AndroidManifest.GetAttribute(c, "name") as string == VrModeKey);
        if (appLevel == null)
            return;

        object? value = AndroidManifest.GetAttribute(appLevel, "value");
        manifest.Application.Children.Remove(appLevel);
        if (value == null)
            return;

        foreach (AxmlElement activity in manifest.VrActivities.ToArray())
        {
            if (activity.Children.Any(c => c.Name == "meta-data" && AndroidManifest.GetAttribute(c, "name") as string == VrModeKey))
                continue;
            AndroidManifest.AddChild(activity, "meta-data", ("name", VrModeKey), ("value", value));
        }
        logger.Debug($"Moved {VrModeKey}={value} from the application to its VR activities");
    }
}
