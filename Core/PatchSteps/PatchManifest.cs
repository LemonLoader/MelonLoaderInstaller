using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuestPatcher.Axml;

namespace MelonLoader.Installer.Core.PatchSteps;

// based a lot on
// https://github.com/Lauriethefish/QuestPatcher/blob/main/QuestPatcher.Core/Patching/PatchingManager.cs
internal class PatchManifest : SyncPatchStep
{
    public override string Name => "Patch Android manifest";

    private const int PageSizeCompatEnabled = 32;

    private Patcher? _patcher;
    private IPatchLogger? _logger;

    protected override bool Run(Patcher patcher)
    {
        _patcher = patcher;
        _logger = patcher.Logger;

        bool ok = true;
        AndroidManifest.Edit(patcher.Info.OutputBaseApkPath, manifest =>
        {
            Patch(manifest);
            ok = RunPlugins(manifest);
        });
        if (!ok)
            return false;

        if (patcher.Info.OutputLibApkPath != null)
            AndroidManifest.Edit(patcher.Info.OutputLibApkPath, Patch);

        return true;
    }

    private void Patch(AndroidManifest manifest)
    {
        AddPermissions(manifest);
        AddApplicationFlags(manifest);
        if (!_patcher!.Args.IsSplit)
            RemoveSplitRequirements(manifest);
    }

    private bool RunPlugins(AndroidManifest manifest)
    {
        foreach (Plugin plugin in _patcher!.Plugins.Where(p => p.AppliesTo(_patcher)))
        {
            try
            {
                plugin.PatchManifest(_patcher, manifest);
            }
            catch (Exception ex)
            {
                _logger!.Error($"Plugin {plugin.Name} failed to patch the manifest.", ex);
                return false;
            }
        }

        return true;
    }

    private void AddPermissions(AndroidManifest manifest)
    {
        List<GamePermission> chosen = GamePermissions.Optional.Where(p => _patcher!.Args.Permissions.Contains(p.Id)).ToList();
        foreach (string unknown in _patcher!.Args.Permissions.Where(id => GamePermissions.Find(id) == null))
            _logger!.Warning($"Unknown permission option '{unknown}', ignored");

        foreach (string permission in GamePermissions.Required.Concat(chosen.SelectMany(p => p.Permissions)))
        {
            if (manifest.AddPermission(permission))
                _logger!.Debug($"Adding permission {permission}");
        }

        // Not required, so the game still installs on devices without the feature
        foreach (string feature in chosen.SelectMany(p => p.Features ?? []))
        {
            if (manifest.AddFeature(feature, required: false))
                _logger!.Debug($"Adding optional feature {feature}");
        }
    }

    private void AddApplicationFlags(AndroidManifest manifest)
    {
        AxmlElement app = manifest.Application;

        if (AndroidManifest.SetAttributeIfMissing(app, "debuggable", true))
            _logger!.Debug("Adding debuggable flag");

        if (AndroidManifest.SetAttributeIfMissing(app, "requestLegacyExternalStorage", true))
            _logger!.Debug("Adding legacy external storage flag");

        // Unity's and the game's libraries are often 4 KB-aligned; opting into compat mode lets them load on 16 KB devices.
        // It doesn't hide Android's warning dialog for unaligned libraries; only the user can ("don't show again")
        if (AndroidManifest.SetAttributeIfMissing(app, "pageSizeCompat", PageSizeCompatEnabled))
            _logger!.Debug("Adding page size compat flag");

        // With false, every .so must be stored and page-aligned; ours are compressed and the aligner only does 4 bytes
        _logger!.Debug("Patching extract native libraries flag");
        AndroidManifest.SetAttribute(app, "extractNativeLibs", true);
    }

    // Merged APKs can still declare required splits, which makes Android refuse to install them
    private void RemoveSplitRequirements(AndroidManifest manifest)
    {
        foreach (AxmlElement element in new[] { manifest.Root, manifest.Application })
        {
            foreach (string name in new[] { "requiredSplitTypes", "splitTypes", "isSplitRequired" })
            {
                if (AndroidManifest.RemoveAttribute(element, name))
                    _logger!.Debug($"Removing {name} from {element.Name}");
            }
        }
    }
}
