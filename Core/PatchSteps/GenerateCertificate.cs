namespace MelonLoader.Installer.Core.PatchSteps;

internal class GenerateCertificate : SyncPatchStep
{
    public override string Name => "Prepare signing key";

    protected override bool Run(Patcher patcher)
    {
        if (patcher.Args.SkipSigning)
        {
            patcher.Logger.Info("Skipping signing key generation (SkipSigning enabled)");
            return true;
        }

        SigningKey key;
        if (!string.IsNullOrEmpty(patcher.Args.SigningKeyPem))
        {
            key = SigningKey.FromPem(patcher.Args.SigningKeyPem);
            patcher.Logger.Info("Signing with the provided key");
        }
        else
        {
            key = SigningKey.Generate();
            patcher.Logger.Info("Signing with a new key");
        }

        patcher.Info.SigningKey = key;
        patcher.Info.PemData = key.Pem;
        return true;
    }
}
