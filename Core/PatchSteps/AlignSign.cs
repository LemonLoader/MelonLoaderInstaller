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
        if (patcher.Args.SkipSigning)
        {
            patcher.Logger.Info("Skipping APK signing (aligning modified APKs only)");
            List<string> modifiedApks = [patcher.Info.OutputBaseApkPath];
            if (patcher.Args.IsSplit && patcher.Info.OutputLibApkPath != null)
                modifiedApks.Add(patcher.Info.OutputLibApkPath);

            foreach (string apk in modifiedApks)
            {
                if (!AlignOnly(patcher, apk))
                    return false;
            }

            return true;
        }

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

    private static bool AlignOnly(Patcher patcher, string apk)
    {
        patcher.Logger.Info($"Aligning [ {Path.GetFileName(apk)} ]");

        try
        {
            APKAligner.AlignApk(apk);
            if (patcher.Info.OriginalSigningBlocks.TryGetValue(apk, out byte[]? signingBlock))
            {
                patcher.Logger.Info($"Restoring original signing block [ {Path.GetFileName(apk)} ] ({signingBlock.Length} bytes)");
                ApkSignature.InjectRawSigningBlock(apk, signingBlock);
            }
            return true;
        }
        catch (Exception ex)
        {
            patcher.Logger.Error($"Aligning {Path.GetFileName(apk)} failed", ex);
            return false;
        }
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
