using MelonLoader.Installer.Core;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Where a patch gets MelonLoader and the Unity dependencies from. The defaults (latest release, downloaded
/// dependencies) are what almost everyone wants; the rest is for testing builds and unpublished Unity versions.
/// </summary>
/// <param name="MelonBuild">A specific release or nightly; null means the version the mod index sets for the game, or the latest release.</param>
/// <param name="MelonDataFile">A local melon_data zip; takes precedence over <paramref name="MelonBuild"/>.</param>
/// <param name="UnityDependenciesFile">A local zip or libunity.so; null downloads them for the game's Unity version.</param>
/// <param name="Permissions">Ids of <see cref="GamePermissions.Optional"/> to add; null means the defaults.</param>
/// <param name="LatestRelease">Use the latest release even if the mod index sets another version for the game.</param>
/// <param name="SkipSigning">Keep the original signature and install in place. Only installs on devices with signature checks turned off (e.g. CorePatch).</param>
public sealed record PatchOptions(MelonDataBuild? MelonBuild = null, string? MelonDataFile = null, string? UnityDependenciesFile = null,
    IReadOnlySet<string>? Permissions = null, bool LatestRelease = false, bool SkipSigning = false)
{
    public static PatchOptions Default { get; } = new();

    public IReadOnlySet<string> EffectivePermissions => Permissions ?? GamePermissions.DefaultIds;

    public bool PermissionsAreDefault => EffectivePermissions.SetEquals(GamePermissions.DefaultIds);

    /// <summary>Whether the MelonLoader version is left to the mod index.</summary>
    public bool UsesGameVersion => MelonBuild == null && MelonDataFile == null && !LatestRelease;

    public bool IsDefault => UsesGameVersion && UnityDependenciesFile == null && PermissionsAreDefault && !SkipSigning;

    public string PermissionsDescription
    {
        get
        {
            string[] names = GamePermissions.Optional.Where(p => EffectivePermissions.Contains(p.Id)).Select(p => p.Name).ToArray();
            string list = string.Join(", ", ["Storage", "Internet", .. names]);
            return PermissionsAreDefault ? $"{list} (default)" : list;
        }
    }

    public string MelonDataDescription =>
        MelonDataFile != null ? $"Local file: {Path.GetFileName(MelonDataFile)}" : MelonBuild?.DisplayName ?? "Latest release";

    public string UnityDependenciesDescription =>
        UnityDependenciesFile != null ? $"Local file: {Path.GetFileName(UnityDependenciesFile)}" : "Automatic";

    public string SigningDescription =>
        SkipSigning ? "Original signature kept" : "Automatic";
}
