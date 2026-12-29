using MelonLoader.Installer.Core.Inputs;
using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class ExtractUnityLibs : SyncPatchStep
{
    public override string Name => "Extract Unity libraries";

    protected override bool Run(Patcher patcher)
    {
        string? source = patcher.Info.UnityDependenciesFile;
        if (source == null || !File.Exists(source))
        {
            patcher.Logger.Error("No Unity dependencies to extract.");
            return false;
        }

        patcher.Logger.Debug($"Extracting Unity dependencies [ {source} ]");
        UnityDependencyPackage.Extract(source, Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a"), patcher.Logger, patcher.Args.TempDirectory);
        return true;
    }
}
