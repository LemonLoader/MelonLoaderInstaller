using QuestPatcher.Axml;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace MelonLoader.Installer.Core;

/// <summary>
/// An APK's AndroidManifest.xml (binary AXML), with helpers for the edits patches usually make.
/// </summary>
/// <remarks>
/// android: attributes are set by name; their resource ids come from <see cref="AndroidAttributes"/>. Values may be
/// string, bool or int. For anything not covered here, <see cref="Root"/> is the full element tree.
/// <code>
/// public override void PatchManifest(Patcher patcher, AndroidManifest manifest)
/// {
///     manifest.AddPermission("android.permission.BLUETOOTH_CONNECT");
///     manifest.AddFeature("oculus.software.handtracking", required: false);
///     manifest.SetMetaData("com.oculus.handtracking.version", "V2.0");
///     AndroidManifest.SetAttribute(manifest.Application, "usesCleartextTraffic", true);
/// }
/// </code>
/// </remarks>
public sealed class AndroidManifest
{
    public static readonly Uri AndroidNamespace = new("http://schemas.android.com/apk/res/android");

    public const string EntryName = "AndroidManifest.xml";

    /// <summary>
    /// The &lt;manifest&gt; element.
    /// </summary>
    public AxmlElement Root { get; }

    public AndroidManifest(AxmlElement root)
    {
        if (root.Name != "manifest")
            throw new ArgumentException($"Expected a <manifest> root element, got <{root.Name}>.", nameof(root));
        Root = root;
    }

    public static AndroidManifest Load(Stream stream) => new(AxmlLoader.LoadDocument(stream));

    public void Save(Stream stream) => AxmlSaver.SaveDocument(stream, Root);

    /// <summary>
    /// Opens the manifest inside <paramref name="apkPath"/>, runs <paramref name="edit"/> and writes it back.
    /// </summary>
    public static void Edit(string apkPath, Action<AndroidManifest> edit)
    {
        using FileStream zipStream = new(apkPath, FileMode.Open);
        using ZipArchive archive = new(zipStream, ZipArchiveMode.Update);

        ZipArchiveEntry entry = archive.GetEntry(EntryName) ?? throw new InvalidDataException($"{Path.GetFileName(apkPath)} has no {EntryName}.");

        AndroidManifest manifest;
        using (Stream read = entry.Open())
        using (MemoryStream buffer = new())
        {
            read.CopyTo(buffer);
            buffer.Position = 0;
            manifest = Load(buffer);
        }

        edit(manifest);

        using MemoryStream saved = new();
        manifest.Save(saved);
        using Stream write = entry.Open();
        write.SetLength(0);
        saved.Position = 0;
        saved.CopyTo(write);
    }

    /// <summary>
    /// The &lt;application&gt; element, created if missing.
    /// </summary>
    public AxmlElement Application => Root.Children.FirstOrDefault(c => c.Name == "application") ?? AddChild(Root, "application");

    public string PackageName => (string)Root.Attributes.First(a => a.Name == "package" && a.Namespace == null).Value;

    // ---- permissions -------------------------------------------------------------------------------------------

    public IEnumerable<string> Permissions => Named(Root, "uses-permission");

    public bool HasPermission(string name) => FindNamed(Root, "uses-permission", name) != null;

    /// <returns>false if the manifest already declared it.</returns>
    public bool AddPermission(string name, int? maxSdkVersion = null)
    {
        if (HasPermission(name))
            return false;

        AxmlElement element = AddChild(Root, "uses-permission", ("name", name));
        if (maxSdkVersion.HasValue)
            SetAttribute(element, "maxSdkVersion", maxSdkVersion.Value);
        return true;
    }

    public bool RemovePermission(string name) => Root.Children.Remove(FindNamed(Root, "uses-permission", name)!);

    // ---- features ----------------------------------------------------------------------------------------------

    public IEnumerable<string> Features => Named(Root, "uses-feature");

    public bool HasFeature(string name) => FindNamed(Root, "uses-feature", name) != null;

    /// <summary>
    /// Declares a feature. Not required by default, so devices without it can still install the game.
    /// </summary>
    /// <returns>false if the manifest already declared it (its required flag is left as is).</returns>
    public bool AddFeature(string name, bool required = false)
    {
        if (HasFeature(name))
            return false;

        AddChild(Root, "uses-feature", ("name", name), ("required", required));
        return true;
    }

    public bool RemoveFeature(string name) => Root.Children.Remove(FindNamed(Root, "uses-feature", name)!);

    // ---- application meta-data ---------------------------------------------------------------------------------

    /// <summary>
    /// The android:value of the application's &lt;meta-data&gt; named <paramref name="name"/>, or null.
    /// </summary>
    public object? GetMetaData(string name) => FindNamed(Application, "meta-data", name) is AxmlElement e ? GetAttribute(e, "value") : null;

    /// <summary>
    /// Adds the application's &lt;meta-data&gt; or replaces its value.
    /// </summary>
    public void SetMetaData(string name, object value)
    {
        AxmlElement element = FindNamed(Application, "meta-data", name) ?? AddChild(Application, "meta-data", ("name", name));
        SetAttribute(element, "value", value);
    }

    public bool RemoveMetaData(string name) => Application.Children.Remove(FindNamed(Application, "meta-data", name)!);

    // ---- components --------------------------------------------------------------------------------------------

    public IEnumerable<AxmlElement> Activities => Application.Children.Where(c => c.Name is "activity" or "activity-alias");

    /// <summary>
    /// The activity started from the launcher (MAIN action, LAUNCHER or LEANBACK_LAUNCHER/INFO category), or null.
    /// </summary>
    public AxmlElement? LauncherActivity => Activities.FirstOrDefault(activity =>
        activity.Children.Where(c => c.Name == "intent-filter").Any(filter =>
            filter.Children.Any(c => c.Name == "action" && GetAttribute(c, "name") as string == "android.intent.action.MAIN") &&
            filter.Children.Any(c => c.Name == "category" && GetAttribute(c, "name") is "android.intent.category.LAUNCHER"
                or "android.intent.category.LEANBACK_LAUNCHER" or "android.intent.category.INFO")));

    // ---- generic element and attribute helpers -----------------------------------------------------------------

    /// <summary>
    /// The android:<paramref name="name"/> attribute's value, or null.
    /// </summary>
    public static object? GetAttribute(AxmlElement element, string name) => FindAttribute(element, name)?.Value;

    /// <summary>
    /// Sets android:<paramref name="name"/> (string, bool or int), adding it if missing.
    /// </summary>
    /// <exception cref="ArgumentException">Android has no public attribute with that name.</exception>
    public static void SetAttribute(AxmlElement element, string name, object value)
    {
        AxmlAttribute? existing = FindAttribute(element, name);
        if (existing != null)
        {
            existing.Value = value;
            return;
        }

        int id = AndroidAttributes.GetId(name) ?? throw new ArgumentException($"android:{name} is not a known Android attribute.", nameof(name));
        element.Attributes.Add(new AxmlAttribute(name, AndroidNamespace, id, value));
    }

    /// <summary>
    /// Sets android:<paramref name="name"/> only if the element doesn't have it yet.
    /// </summary>
    /// <returns>true if it was added.</returns>
    public static bool SetAttributeIfMissing(AxmlElement element, string name, object value)
    {
        if (FindAttribute(element, name) != null)
            return false;
        SetAttribute(element, name, value);
        return true;
    }

    public static bool RemoveAttribute(AxmlElement element, string name) => element.Attributes.Remove(FindAttribute(element, name)!);

    /// <summary>
    /// Appends a &lt;<paramref name="tag"/>&gt; child with the given android: attributes.
    /// </summary>
    public static AxmlElement AddChild(AxmlElement parent, string tag, params (string Name, object Value)[] attributes)
    {
        AxmlElement element = new(tag);
        foreach ((string name, object value) in attributes)
            SetAttribute(element, name, value);
        parent.Children.Add(element);
        return element;
    }

    private static AxmlAttribute? FindAttribute(AxmlElement element, string name) =>
        element.Attributes.FirstOrDefault(a => a.Name == name && a.Namespace == AndroidNamespace);

    private static AxmlElement? FindNamed(AxmlElement parent, string tag, string name) =>
        parent.Children.FirstOrDefault(c => c.Name == tag && GetAttribute(c, "name") as string == name);

    private static IEnumerable<string> Named(AxmlElement parent, string tag) =>
        parent.Children.Where(c => c.Name == tag).Select(c => GetAttribute(c, "name")).OfType<string>();
}
