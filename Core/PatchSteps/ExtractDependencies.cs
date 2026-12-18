using System.IO.Compression;
using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class ExtractDependencies : SyncPatchStep
{
    public override string Name => "Extract MelonLoader files";

    protected override bool Run(Patcher patcher)
    {
        patcher.Logger.Debug($"Extracting [ {patcher.Args.MelonDataPath} ] to [ {patcher.Info.LemonDataDirectory} ]");

        {
            using FileStream zipStream = new(patcher.Args.MelonDataPath, FileMode.Open);
            using ZipArchive archive = new(zipStream, ZipArchiveMode.Read);
            archive.ExtractToDirectory(patcher.Info.LemonDataDirectory);
        }

        return true;
    }
}
