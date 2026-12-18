using UnityVersion = AssetRipper.Primitives.UnityVersion;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class DetectUnityVersion : SyncPatchStep
{
    public override string Name => "Detect Unity version";

    protected override bool Run(Patcher patcher)
    {
        if (patcher.Args.UnityVersion != null && patcher.Args.UnityVersion != UnityVersion.MinVersion)
        {
            patcher.Logger.Info($"Unity version: {patcher.Args.UnityVersion}");
            return true;
        }

        UnityVersion version = UnityVersionReader.FromApk(patcher.Info.OutputBaseApkPath, patcher.Logger);
        if (version == UnityVersion.MinVersion)
        {
            patcher.Args.UnityVersion = UnityVersion.MinVersion;
            patcher.Logger.Error("Could not detect the game's Unity version, cannot patch.");
            return false;
        }

        patcher.Args.UnityVersion = version;
        patcher.Logger.Info($"Unity version: {version}");
        return true;
    }
}
