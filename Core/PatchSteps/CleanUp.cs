using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class CleanUp : SyncPatchStep
{
    public override string Name => "Clean up";

    protected override bool Run(Patcher patcher)
    {
        patcher.Logger.Debug("Removing temporary patch files");

        try
        {
            // Input files (melon data, local Unity dependencies) belong to the caller and are left alone
            foreach (string file in patcher.Info.CreatedFiles)
                DeleteFile(file);

            DeleteDir(patcher.Info.LemonDataDirectory);
            DeleteDir(patcher.Info.UnityNativeDirectory);

            string extraLibPath = Path.Combine(patcher.Args.TempDirectory, "extraLibraries.zip");
            DeleteFile(extraLibPath);
        }
        catch (System.Exception ex)
        {
            // Not fatal, the patched APKs are already written.
            patcher.Logger.Warning($"Failed to clean up leftover data: {ex.Message}");
        }

        return true;
    }

    private static void DeleteFile(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static void DeleteDir(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, true);
    }
}
