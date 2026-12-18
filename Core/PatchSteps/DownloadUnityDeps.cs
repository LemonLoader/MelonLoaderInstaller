using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class DownloadUnityDeps : IPatchStep
{
    public string Name => "Get Unity dependencies";

    public async Task<bool> RunAsync(Patcher patcher, CancellationToken cancellationToken)
    {
        if (File.Exists(patcher.Args.UnityDependenciesPath))
        {
            patcher.Logger.Info("Using the provided local Unity dependencies");
            return true;
        }

        if (!patcher.Args.UnityVersion.HasValue)
        {
            patcher.Logger.Error("Unity version is unknown, cannot pick Unity dependencies.");
            return false;
        }

        string url = LemonDownloads.GetUnityDependencyUrl(patcher.Args.UnityVersion.Value);
        string destination = Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a", "libunity.so");

        try
        {
            patcher.Logger.Info($"Downloading libunity.so for Unity {patcher.Args.UnityVersion.Value}");
            await LemonDownloads.DownloadFileAsync(patcher.Http, url, destination, patcher.Logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            patcher.Logger.Error($"Failed to download Unity dependencies from {url}. If this Unity version is not published there, " +
                "generate the dependencies yourself and use \"Patch with Local Unity Dependencies\".", ex);
            return false;
        }

        return true;
    }
}
