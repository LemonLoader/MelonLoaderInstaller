using MelonLoader.Installer.Core.PatchSteps;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Progress information raised before each patch step runs.
/// </summary>
public readonly record struct PatchStepProgress(int StepIndex, int StepCount, string StepName);

/// <summary>
/// Main class that handles running a patch.
/// </summary>
/// <remarks>
/// The patcher only works on files at the paths given in <see cref="PatchArguments"/> and talks to the network
/// through <see cref="Http"/>, so it can run anywhere .NET can: Android, Windows, or a browser through WebAssembly,
/// where the paths live in the in-memory file system and the host supplies an <see cref="HttpClient"/> that can
/// reach the downloads (for example through a CORS proxy).
/// </remarks>
public class Patcher(PatchArguments arguments, IPatchLogger logger, HttpClient? httpClient = null)
{
    public PatchArguments Args { get; internal set; } = arguments;
    public IPatchLogger Logger { get; internal set; } = logger;
    public PatchInfo Info { get; internal set; } = new(arguments);

    /// <summary>
    /// HTTP client used for any download the patch needs.
    /// </summary>
    public HttpClient Http { get; } = httpClient ?? LemonDownloads.SharedClient;

    /// <summary>
    /// Plugins that will run during this patch. Defaults to the globally loaded plugins.
    /// </summary>
    public IReadOnlyList<Plugin> Plugins { get; init; } = Plugin.LoadedPlugins.ToArray();

    /// <summary>
    /// Raised before each step runs.
    /// </summary>
    public event Action<PatchStepProgress>? StepStarted;

    /// <summary>
    /// Adds a dex file to the patched base APK as the next classesN.dex. Call it from <see cref="Plugin.Run"/>.
    /// </summary>
    /// <returns>The entry name it was added as; see <see cref="ApkDex.Add(string, byte[])"/>.</returns>
    /// <param name="replacingClass">If set, a dex in the APK that defines this class (e.g. <c>Lcom/example/MyMod;</c>) is
    /// replaced instead, such as an older version from an earlier patch.</param>
    public string AddDex(byte[] dex, string? replacingClass = null)
    {
        string name = ApkDex.Add(Info.OutputBaseApkPath, dex, replacingClass);
        Logger.Info($"Added dex as {name}");
        return name;
    }

    /// <inheritdoc cref="AddDex(byte[])"/>
    public string AddDex(string dexPath, string? replacingClass = null) => AddDex(File.ReadAllBytes(dexPath), replacingClass);

    public async Task<bool> RunAsync(CancellationToken cancellationToken = default)
    {
        Stopwatch total = Stopwatch.StartNew();

        IPatchStep[] steps =
        [
            new DetectUnityVersion(),
            new DownloadUnityDeps(),
            new ExtractDependencies(),
            new ExtractUnityLibs(),
            new PatchManifest(),
            new InstallDexFiles(),
            new AddLoadingScreen(),
            new AddVrSplash(),
            new InstallPlugins(),
            new RepackAPK(),
            new GenerateCertificate(),
            new AlignSign(),
            new CleanUp(),
        ];

        try
        {
            Info.CreateDirectories();
            CopyInputApks();

            if (Args.SkipSigning && !CaptureOriginalSigningBlocks())
                return false;

            for (int i = 0; i < steps.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IPatchStep step = steps[i];
                StepStarted?.Invoke(new PatchStepProgress(i, steps.Length, step.Name));
                Logger.Info($"[Step {i + 1}/{steps.Length}] {step.Name}");

                Stopwatch stepTime = Stopwatch.StartNew();
                bool ok = await step.RunAsync(this, cancellationToken).ConfigureAwait(false);
                Logger.Debug($"{step.Name} finished in {stepTime.Elapsed.TotalSeconds:0.00}s");

                if (!ok)
                {
                    Logger.Error($"Step \"{step.Name}\" failed, patching stopped.");
                    return false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Warning("Patching was cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("Patching failed with an unexpected error.", ex);
            return false;
        }

        Logger.Info($"Patcher finished in {total.Elapsed.TotalSeconds:0.0}s");
        return true;
    }

    private bool CaptureOriginalSigningBlocks()
    {
        List<string> targets = [Info.OutputBaseApkPath];
        if (Args.IsSplit && Info.OutputLibApkPath != null)
            targets.Add(Info.OutputLibApkPath);

        foreach (string apk in targets)
        {
            try
            {
                if (ApkSignature.ExtractRawSigningBlock(apk) is byte[] raw)
                {
                    Info.OriginalSigningBlocks[apk] = raw;
                    Logger.Debug($"Captured original APK Signing Block from [ {Path.GetFileName(apk)} ] ({raw.Length} bytes)");
                }
                else
                {
                    Logger.Debug($"No V2/V3 APK Signing Block in [ {Path.GetFileName(apk)} ] (V1-only or unsigned)");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Couldn't read the original signature of [ {Path.GetFileName(apk)} ], so it can't be kept", ex);
                return false;
            }
        }

        return true;
    }

    private void CopyInputApks()
    {
        if (!Path.Exists(Info.OutputBaseApkPath))
        {
            Logger.Debug($"Copying [ {Args.TargetApkPath} ] to [ {Info.OutputBaseApkPath} ]");
            File.Copy(Args.TargetApkPath, Info.OutputBaseApkPath);
        }

        if (Args.IsSplit && !string.IsNullOrEmpty(Args.LibraryApkPath) && !Path.Exists(Info.OutputLibApkPath))
        {
            Logger.Debug($"Copying [ {Args.LibraryApkPath} ] to [ {Info.OutputLibApkPath} ]");
            File.Copy(Args.LibraryApkPath, Info.OutputLibApkPath!);
        }

        for (int i = 0; i < Args.ExtraSplitApkPaths.Length; i++)
        {
            string from = Args.ExtraSplitApkPaths[i];
            string to = Info.OutputExtraApkPaths![i];

            if (!File.Exists(to))
            {
                Logger.Debug($"Copying [ {from} ] to [ {to} ]");
                File.Copy(from, to);
            }
        }
    }
}
