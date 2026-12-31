using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class InstallDexFiles : SyncPatchStep
{
    public override string Name => "Install dex files";

    protected override bool Run(Patcher patcher)
    {
        // newer lemon versions use .NET's android-arm64 runtime, whose crypto needs Java classes from a dex
        string nativePath = Path.Combine(patcher.Info.LemonDataDirectory, "dotnet", "native");
        if (!Directory.Exists(nativePath))
        {
            patcher.Logger.Info("This MelonLoader build has no .NET dex file to install.");
            return true;
        }

        string dexPath = Path.Combine(nativePath, "libSystem.Security.Cryptography.Native.Android.dex");
        if (!File.Exists(dexPath))
        {
            patcher.Logger.Error(".NET runtime doesn't contain a required dex file, the patched app may not function!");
            return true;
        }

        // Replaces the copy from an earlier patch, which may be from another .NET version
        string name = ApkDex.Add(patcher.Info.OutputBaseApkPath, File.ReadAllBytes(dexPath), "Lnet/dot/android/crypto/PalPbkdf2;");
        patcher.Logger.Info($"Installed the .NET dex file as {name}");

        return true;
    }
}
