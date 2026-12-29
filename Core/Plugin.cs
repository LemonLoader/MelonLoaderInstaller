using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;

namespace MelonLoader.Installer.Core;

public abstract class Plugin
{
    internal static readonly List<Plugin> LoadedPlugins = [];

    /// <summary>
    /// Plugins that will be used by the next patch.
    /// </summary>
    public static IReadOnlyList<Plugin> Loaded => LoadedPlugins;

    public static void ClearPlugins()
    {
        LoadedPlugins.Clear();
    }

    /// <summary>
    /// Loads plugins from an assembly on disk, replacing loaded plugins with the same name.
    /// Not available in the browser, where hosts should add plugin instances with <see cref="AddPlugin"/>.
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    [RequiresUnreferencedCode("Plugins are loaded by reflection.")]
    public static Plugin[]? LoadPlugin(string pluginPath, IPatchLogger? logger = null)
    {
        try
        {
            Assembly pluginAssembly = Assembly.LoadFile(pluginPath);

            Plugin[] pluginInstances = pluginAssembly.GetTypes()
                .Where(type => !type.IsAbstract && typeof(Plugin).IsAssignableFrom(type))
                .Select(type => Activator.CreateInstance(type) as Plugin)
                .OfType<Plugin>()
                .ToArray();

            if (pluginInstances.Length == 0)
            {
                logger?.Warning($"{pluginPath} does not contain any LemonLoader plugins.");
                return null;
            }

            foreach (Plugin pluginInstance in pluginInstances)
                AddPlugin(pluginInstance);

            return pluginInstances;
        }
        catch (Exception ex)
        {
            logger?.Error($"Failed to load plugin from {pluginPath}", ex);
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    /// <summary>
    /// Adds a plugin instance, replacing any loaded plugin with the same name.
    /// </summary>
    public static void AddPlugin(Plugin plugin)
    {
        LoadedPlugins.RemoveAll(p => p.Name == plugin.Name);
        LoadedPlugins.Add(plugin);
    }

    /// <summary>
    /// Removes a loaded plugin by name. Returns false if none was loaded with that name.
    /// </summary>
    public static bool RemovePlugin(string name) => LoadedPlugins.RemoveAll(p => p.Name == name) > 0;

    /// <summary>
    /// Name of the patch plugin, used for logging and identification
    /// </summary>
    public abstract string Name { get; }
    /// <summary>
    /// Array of compatible package names that this plugin can work with. e.g. ["com.example.package1", "com.example.package2"]
    /// </summary>
    public abstract string[] CompatiblePackages { get; }
    /// <summary>
    /// Called when the InstallPlugins patch step is ran
    /// </summary>
    public abstract bool Run(Patcher patcher);

    /// <summary>
    /// Called while the base APK's manifest is being patched, after the installer's own changes and before it is
    /// saved. Override it to add permissions, features, meta-data or attributes without opening the APK yourself.
    /// To edit a manifest at another time, use <see cref="AndroidManifest.Edit"/>.
    /// </summary>
    public virtual void PatchManifest(Patcher patcher, AndroidManifest manifest)
    {
    }

    /// <summary>
    /// Whether this plugin should run for the app being patched.
    /// </summary>
    internal bool AppliesTo(Patcher patcher) =>
        // the package name ends up being empty on windows when patching without a device
        string.IsNullOrEmpty(patcher.Args.PackageName) || CompatiblePackages.Contains(patcher.Args.PackageName);
}
