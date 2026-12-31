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

        var sources = await UnityDependencySources.ResolveAsync(patcher.Http, patcher.Args.UnityVersion.Value, patcher.Logger, cancellationToken: cancellationToken).ConfigureAwait(false);
        string? destination = null;

        for (int i = 0; i < sources.Count; i++)
        {
            UnityDependencySource source = sources[i];
            bool last = i == sources.Count - 1;
            // The China repo serves a bare libunity.so; UnityDependencyPackage reads either
            string path = Path.Combine(patcher.Args.TempDirectory, source.Url.EndsWith(".zip", StringComparison.Ordinal) ? "unity_download.zip" : "unity_download.so");

            try
            {
                patcher.Logger.Info($"Downloading libunity.so for Unity {patcher.Args.UnityVersion.Value} from {source.Description}");
                if (source.Note != null)
                    patcher.Logger.Warning(source.Note);

                if (!patcher.Info.CreatedFiles.Contains(path))
                    patcher.Info.CreatedFiles.Add(path);
                await LemonDownloads.DownloadFileAsync(patcher.Http, source.Url, path, patcher.Logger, cancellationToken).ConfigureAwait(false);
                destination = path;
                break;
            }
            catch (Exception ex) when (!last && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                patcher.Logger.Info($"Not available from {source.Description} ({ex.Message}), trying the next source");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                patcher.Logger.Error($"Failed to download Unity dependencies from {source.Url}. If this Unity version is not published there, " +
                    "generate the dependencies yourself and pick them under Advanced options > Unity dependencies.", ex);
                return false;
            }
        }

        if (destination == null)
            return false;

        patcher.Info.UnityDependenciesFile = destination;
        return true;
    }
}
