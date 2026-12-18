using System.IO.Compression;
using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class ExtractUnityLibs : SyncPatchStep
{
    public override string Name => "Extract Unity libraries";

    protected override bool Run(Patcher patcher)
    {
        // we probably got it from the MelonLoader.UnityDependencies repo
        if (!File.Exists(patcher.Args.UnityDependenciesPath))
            return true;

        patcher.Logger.Debug($"Extracting local Unity dependencies [ {patcher.Args.UnityDependenciesPath} ]");

        using FileStream zipStream = new(patcher.Args.UnityDependenciesPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Read);
        archive.ExtractToDirectory(patcher.Info.UnityNativeDirectory);

        // handle unstripped dependencies from udgb
        string libsSubDir = Path.Combine(patcher.Info.UnityNativeDirectory, "Libs");
        if (Directory.Exists(libsSubDir))
            patcher.Info.UnityNativeDirectory = libsSubDir;

        // We are going to be replacing libmain, we don't need any that are included by Unity
        foreach (string file in Directory.GetFiles(patcher.Info.UnityNativeDirectory, "*.so", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "libmain.so")
                File.Delete(file);
        }

        return true;
    }
}
