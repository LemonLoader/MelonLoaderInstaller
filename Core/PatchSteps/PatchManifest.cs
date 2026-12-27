using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using QuestPatcher.Axml;

namespace MelonLoader.Installer.Core.PatchSteps;

// based a lot on
// https://github.com/Lauriethefish/QuestPatcher/blob/main/QuestPatcher.Core/Patching/PatchingManager.cs
internal class PatchManifest : SyncPatchStep
{
    public override string Name => "Patch Android manifest";

    private static readonly Uri AndroidNamespaceUri = new("http://schemas.android.com/apk/res/android");

    private const int NameAttributeResourceId = 16842755;
    private const int DebuggableAttributeResourceId = 16842767;
    private const int LegacyStorageAttributeResourceId = 16844291;
    private const int ExtractNativeLibsAttributeResourceId = 16844010;
    private const int RequiredAttributeResourceId = 16843406;
    private const int PageSizeCompatAttributeResourceId = 16844459;
    private const int PageSizeCompatEnabled = 32;

    private Patcher? _patcher;
    private IPatchLogger? _logger;

    protected override bool Run(Patcher patcher)
    {
        _patcher = patcher;
        _logger = patcher.Logger;

        PatchAPK(patcher.Info.OutputBaseApkPath);
        if (patcher.Info.OutputLibApkPath != null)
            PatchAPK(patcher.Info.OutputLibApkPath);

        return true;
    }

    private void PatchAPK(string apkPath)
    {
        using FileStream zipStream = new(apkPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Read | ZipArchiveMode.Update);

        ZipArchiveEntry manifestEntry = archive.Entries.First(a => a.Name == "AndroidManifest.xml");
        using Stream manifestStream = manifestEntry.Open();
        using MemoryStream memoryStream = new();

        manifestStream.CopyTo(memoryStream);
        memoryStream.Position = 0;

        AxmlElement manifest = AxmlLoader.LoadDocument(memoryStream);
        AddPermissions(manifest);
        AddApplicationFlags(manifest);
        if (!_patcher!.Args.IsSplit)
            RemoveSplitRequirements(manifest);

        _logger?.Debug($"Writing modified manifest to [ {Path.GetFileName(apkPath)} ]");

        using MemoryStream saveStream = new();
        AxmlSaver.SaveDocument(saveStream, manifest);
        saveStream.Position = 0;
        manifestStream.SetLength(0);

        saveStream.CopyTo(manifestStream);
    }

    private void AddPermissions(AxmlElement manifest)
    {
        List<GamePermission> chosen = GamePermissions.Optional.Where(p => _patcher!.Args.Permissions.Contains(p.Id)).ToList();
        foreach (string unknown in _patcher!.Args.Permissions.Where(id => GamePermissions.Find(id) == null))
            _logger!.Warning($"Unknown permission option '{unknown}', ignored");

        HashSet<string> existingPermissions = GetExistingChildren(manifest, "uses-permission");
        foreach (string permission in GamePermissions.Required.Concat(chosen.SelectMany(p => p.Permissions)).Distinct())
        {
            if (!existingPermissions.Add(permission))
                continue;

            _logger!.Debug($"Adding permission {permission}");
            AxmlElement permElement = new("uses-permission");
            AddNameAttribute(permElement, permission);
            manifest.Children.Add(permElement);
        }

        HashSet<string> existingFeatures = GetExistingChildren(manifest, "uses-feature");
        foreach (string feature in chosen.SelectMany(p => p.Features ?? []).Distinct())
        {
            if (!existingFeatures.Add(feature))
                continue;

            // Not required, so the game still installs on devices without the feature
            _logger!.Debug($"Adding optional feature {feature}");
            AxmlElement featureElement = new("uses-feature");
            AddNameAttribute(featureElement, feature);
            featureElement.Attributes.Add(new("required", AndroidNamespaceUri, RequiredAttributeResourceId, false));
            manifest.Children.Add(featureElement);
        }
    }

    private void AddApplicationFlags(AxmlElement manifest)
    {
        AxmlElement appElement = manifest.Children.Single(element => element.Name == "application");
        if (!appElement.Attributes.Any(attribute => attribute.Name == "debuggable"))
        {
            _logger!.Debug("Adding debuggable flag");
            appElement.Attributes.Add(new("debuggable", AndroidNamespaceUri, DebuggableAttributeResourceId, true));
        }

        if (!appElement.Attributes.Any(attribute => attribute.Name == "requestLegacyExternalStorage"))
        {
            _logger!.Debug("Adding legacy external storage flag");
            appElement.Attributes.Add(new("requestLegacyExternalStorage", AndroidNamespaceUri, LegacyStorageAttributeResourceId, true));
        }

        // Unity's and the game's libraries are often 4 KB-aligned; opting into compat mode lets them load on 16 KB devices
        // and stops Android 16+ showing its page size warning
        if (!appElement.Attributes.Any(attribute => attribute.Name == "pageSizeCompat"))
        {
            _logger!.Debug("Adding page size compat flag");
            appElement.Attributes.Add(new("pageSizeCompat", AndroidNamespaceUri, PageSizeCompatAttributeResourceId, PageSizeCompatEnabled));
        }

        // This has only been an issue for split APKs
        if (_patcher!.Args.IsSplit)
        {
            _logger!.Debug("Patching extract native libraries flag");
            AxmlAttribute? extract = appElement.Attributes.FirstOrDefault(attribute => attribute.Name == "extractNativeLibs");
            if (extract != null)
                extract.Value = true;
            else
            {
                appElement.Attributes.Add(new("extractNativeLibs", AndroidNamespaceUri, ExtractNativeLibsAttributeResourceId, true));
            }
        }
    }

    // Merged APKs can still declare required splits, which makes Android refuse to install them
    private void RemoveSplitRequirements(AxmlElement manifest)
    {
        string[] names = ["requiredSplitTypes", "splitTypes", "isSplitRequired"];

        foreach (AxmlElement element in manifest.Children.Where(child => child.Name == "application").Prepend(manifest))
        {
            foreach (AxmlAttribute attribute in element.Attributes.Where(a => a.Namespace == AndroidNamespaceUri && names.Contains(a.Name)).ToList())
            {
                _logger!.Debug($"Removing {attribute.Name} from {element.Name}");
                element.Attributes.Remove(attribute);
            }
        }
    }

    private static void AddNameAttribute(AxmlElement element, string name)
    {
        element.Attributes.Add(new("name", AndroidNamespaceUri, NameAttributeResourceId, name));
    }

    private HashSet<string> GetExistingChildren(AxmlElement manifest, string childNames)
    {
        HashSet<string> result = [];

        foreach (AxmlElement element in manifest.Children)
        {
            if (element.Name != childNames) { continue; }

            List<AxmlAttribute> nameAttributes = element.Attributes.Where(attribute => attribute.Namespace == AndroidNamespaceUri && attribute.Name == "name").ToList();
            // Only add children with the name attribute
            if (nameAttributes.Count > 0) { result.Add((string)nameAttributes[0].Value); }
        }

        return result;
    }
}
