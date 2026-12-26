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
            patcher.Info.UnityDependenciesFile = patcher.Args.UnityDependenciesPath;
            return true;
        }

        if (!patcher.Args.UnityVersion.HasValue)
        {
            patcher.Logger.Error("Unity version is unknown, cannot pick Unity dependencies.");
            return false;
        }

        string url = LemonDownloads.GetUnityDependencyUrl(patcher.Args.UnityVersion.Value);
        // The China repo serves a bare libunity.so; UnityDependencyPackage reads either
        string destination = Path.Combine(patcher.Args.TempDirectory, url.EndsWith(".zip", StringComparison.Ordinal) ? "unity_download.zip" : "unity_download.so");

        try
        {
            patcher.Logger.Info($"Downloading libunity.so for Unity {patcher.Args.UnityVersion.Value}");
            patcher.Info.CreatedFiles.Add(destination);
            await LemonDownloads.DownloadFileAsync(patcher.Http, url, destination, patcher.Logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            patcher.Logger.Error($"Failed to download Unity dependencies from {url}. If this Unity version is not published there, " +
                "generate the dependencies yourself and pick them under Advanced options > Unity dependencies.", ex);
            return false;
        }

        patcher.Info.UnityDependenciesFile = destination;
        return true;
    }
}
