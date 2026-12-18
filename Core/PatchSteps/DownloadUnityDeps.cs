using System;
using System.IO;
using System.IO.Compression;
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
        bool compressed = url.EndsWith(".zip", StringComparison.Ordinal);

        string destinationLibrary = Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a", "libunity.so");
        string destinationZip = Path.Combine(patcher.Info.UnityNativeDirectory, "arm64-v8a", "android_libs.zip");

        string destination = compressed ? destinationZip : destinationLibrary;

        try
        {
            patcher.Logger.Info($"Downloading libunity.so for Unity {patcher.Args.UnityVersion.Value}");
            await LemonDownloads.DownloadFileAsync(patcher.Http, url, destination, patcher.Logger, cancellationToken).ConfigureAwait(false);

            if (compressed)
            {
                patcher.Logger.Info($"Extracting libunity.so from {destinationZip}");

                using (FileStream zipStream = new(destinationZip, FileMode.Open))
                {
                    using ZipArchive archive = new(zipStream, ZipArchiveMode.Read);

                    ZipArchiveEntry? entry = archive.GetEntry("libunity.so");
                    if (entry == null)
                    {
                        patcher.Logger.Error($"Downloaded zip does not contain libunity.so. If this Unity version is not published there, " +
                            "generate the dependencies yourself and use \"Patch with Local Unity Dependencies\".");
                    }
                    else
                        entry.ExtractToFile(destinationLibrary, overwrite: true);
                }

                File.Delete(destinationZip);

                return File.Exists(destinationLibrary);
            }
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
