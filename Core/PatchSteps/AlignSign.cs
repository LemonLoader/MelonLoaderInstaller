using MelonLoader.Installer.Core.Utilities.Signing;
using System;
using System.Collections.Generic;
using System.IO;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class AlignSign : SyncPatchStep
{
    public override string Name => "Sign APKs";

    protected override bool Run(Patcher patcher)
    {
        // Aligning occurs after V1 signing
        List<string> apks = [patcher.Info.OutputBaseApkPath];
        if (patcher.Args.IsSplit && patcher.Info.OutputLibApkPath != null)
            apks.Add(patcher.Info.OutputLibApkPath);
        if (patcher.Info.OutputExtraApkPaths != null)
            apks.AddRange(patcher.Info.OutputExtraApkPaths);

        foreach (string apk in apks)
        {
            if (!Sign(patcher, apk))
                return false;
        }

        return true;
    }

    private static bool Sign(Patcher patcher, string apk)
    {
        patcher.Logger.Info($"Signing [ {Path.GetFileName(apk)} ]");

        try
        {
            APKSigner signer = new(patcher.Info.PemData, patcher.Logger);
            signer.Sign(apk);
            return true;
        }
        catch (Exception ex)
        {
            patcher.Logger.Error($"Signing {Path.GetFileName(apk)} failed", ex);
            return false;
        }
    }
}
