using System.Linq;

namespace MelonLoader.Installer.Core.PatchSteps;

internal class InstallPlugins : SyncPatchStep
{
    public override string Name => "Run plugins";

    protected override bool Run(Patcher patcher)
    {
        if (patcher.Plugins.Count == 0)
        {
            patcher.Logger.Debug("No plugins loaded");
            return true;
        }

        foreach (Plugin plugin in patcher.Plugins)
        {
            if (!plugin.AppliesTo(patcher))
            {
                patcher.Logger.Warning($"Skipping plugin {plugin.Name}: it does not support {patcher.Args.PackageName}");
                continue;
            }

            patcher.Logger.Info($"Running plugin: {plugin.Name}");
            if (!plugin.Run(patcher))
            {
                patcher.Logger.Error($"Plugin {plugin.Name} failed.");
                return false;
            }
        }

        return true;
    }
}
