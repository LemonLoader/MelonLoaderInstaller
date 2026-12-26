using MelonLoader.Installer.Core.Inputs;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class ExtractDependencies : SyncPatchStep
{
    public override string Name => "Extract MelonLoader files";

    protected override bool Run(Patcher patcher)
    {
        patcher.Logger.Debug($"Extracting [ {patcher.Args.MelonDataPath} ] to [ {patcher.Info.LemonDataDirectory} ]");
        MelonDataPackage.Extract(patcher.Args.MelonDataPath, patcher.Info.LemonDataDirectory, patcher.Logger, patcher.Args.TempDirectory);
        return true;
    }
}
