using System.Collections.Generic;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Public-facing class for user set information
/// </summary>
public class PatchArguments
{
    public string TargetApkPath { get; internal set; } = "";
    public string LibraryApkPath { get; internal set; } = "";
    public string[] ExtraSplitApkPaths { get; internal set; } = [];

    public string OutputApkDirectory { get; internal set; } = "";

    public string TempDirectory { get; internal set; } = "";

    public string MelonDataPath { get; internal set; } = "";
    public string UnityDependenciesPath { get; internal set; } = "";

    public AssetRipper.Primitives.UnityVersion? UnityVersion { get; internal set; }
    public string PackageName { get; internal set; } = "";

    public bool IsSplit { get; internal set; }

    /// <summary>
    /// Ids of <see cref="GamePermissions.Optional"/> entries to add to the game. Storage and internet are always added.
    /// </summary>
    public IReadOnlySet<string> Permissions { get; init; } = GamePermissions.DefaultIds;

    /// <summary>
    /// PEM of the key to sign with (see <see cref="SigningKey"/>), or null to generate a new one. Using the key an
    /// installed patched copy was signed with lets the new APK install over it as an update.
    /// </summary>
    public string? SigningKeyPem { get; init; }

    /// <summary>
    /// When true, skips generating a signing key and signing the patched APKs (still zip-aligns modified APKs).
    /// Intended for devices with signature verification disabled (e.g. CorePatch) or external signing.
    /// </summary>
    public bool SkipSigning { get; init; }

    public PatchArguments(string targetApkPath, string libraryApkPath, string[] extraSplitApkPaths, string outputApkDirectory, string tempDirectory, string melonDataPath, string unityDependenciesPath, AssetRipper.Primitives.UnityVersion? unityVersion, string packageName, bool isSplit)
    {
        TargetApkPath = targetApkPath;
        LibraryApkPath = libraryApkPath;
        ExtraSplitApkPaths = extraSplitApkPaths;
        OutputApkDirectory = outputApkDirectory;
        TempDirectory = tempDirectory;
        MelonDataPath = melonDataPath;
        UnityDependenciesPath = unityDependenciesPath;
        UnityVersion = unityVersion;
        PackageName = packageName;
        IsSplit = isSplit;
    }
}