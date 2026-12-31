using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Class for storing patch information
/// </summary>
public class PatchInfo
{
    public string LemonDataDirectory { get; } = "";

    public string UnityNativeDirectory { get; internal set; } = "";

    public string OutputBaseApkPath { get; } = "";
    public string? OutputLibApkPath { get; } = null;
    public string[]? OutputExtraApkPaths { get; } = null;

    public string PemData { get; internal set; } = "";

    /// <summary>
    /// The key the APKs were signed with: <see cref="PatchArguments.SigningKeyPem"/>, or a new one. Store it to sign
    /// later patches of the same game with it, so they install as updates.
    /// </summary>
    public SigningKey? SigningKey { get; internal set; }

    /// <summary>
    /// The Unity dependencies in use: the provided file, or the one downloaded for the detected Unity version.
    /// </summary>
    public string? UnityDependenciesFile { get; internal set; }

    /// <summary>
    /// Files the patcher itself created, removed by the clean up step.
    /// </summary>
    internal System.Collections.Generic.List<string> CreatedFiles { get; } = [];

    /// <summary>
    /// Original raw APK Signing Blocks captured before patching, keyed by output APK path,
    /// so SkipSigning can restore the original V2/V3 certificate block after repacking and aligning.
    /// </summary>
    internal System.Collections.Generic.Dictionary<string, byte[]> OriginalSigningBlocks { get; } = [];

    private readonly PatchArguments _arguments;

    internal PatchInfo(PatchArguments arguments)
    {
        _arguments = arguments;

        LemonDataDirectory = Path.Combine(arguments.TempDirectory, "lemon_data");

        UnityNativeDirectory = Path.Combine(arguments.TempDirectory, "unity");

        OutputBaseApkPath = Path.Combine(arguments.OutputApkDirectory, "base.apk");
        if (_arguments.IsSplit)
            OutputLibApkPath = Path.Combine(arguments.OutputApkDirectory, Path.GetFileName(arguments.LibraryApkPath));
        if (_arguments.ExtraSplitApkPaths != null)
            OutputExtraApkPaths = _arguments.ExtraSplitApkPaths.Select(p => Path.Combine(arguments.OutputApkDirectory, Path.GetFileName(p))).ToArray();
    }

    internal void CreateDirectories()
    {
        Directory.CreateDirectory(_arguments.TempDirectory);
        Directory.CreateDirectory(LemonDataDirectory);
    }
}
