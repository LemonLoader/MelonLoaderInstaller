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
/// string, bool, int or a <see cref="Reference"/>. For anything not covered here, <see cref="Root"/> is the full element tree.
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

    // ---- package visibility (<queries>) ------------------------------------------------------------------------

    /// <summary>
    /// The manifest's &lt;queries&gt; element, created if missing.
    /// </summary>
    public AxmlElement Queries => Root.Children.FirstOrDefault(c => c.Name == "queries") ?? AddChild(Root, "queries");

    /// <summary>
    /// Declares an intent the app resolves or starts in other apps. Since Android 11 an app can't see other apps'
    /// components for an intent unless it is declared here, e.g. to open links or find apps that handle a file type.
    /// </summary>
    /// <param name="action">e.g. "android.intent.action.VIEW".</param>
    /// <param name="dataScheme">Optional &lt;data android:scheme&gt;, e.g. "https".</param>
    /// <param name="mimeType">Optional &lt;data android:mimeType&gt;, e.g. "image/*".</param>
    /// <param name="categories">Optional categories, e.g. "android.intent.category.BROWSABLE".</param>
    /// <returns>false if an identical &lt;intent&gt; was already declared.</returns>
    public bool AddQueryIntent(string action, string? dataScheme = null, string? mimeType = null, string[]? categories = null)
    {
        categories ??= [];
        bool exists = Root.Children.Where(c => c.Name == "queries")
            .SelectMany(q => q.Children)
            .Any(i => i.Name == "intent" && QueryIntentMatches(i, action, dataScheme, mimeType, categories));
        if (exists)
            return false;

        AxmlElement intent = AddChild(Queries, "intent");
        AddChild(intent, "action", ("name", action));
        foreach (string category in categories)
            AddChild(intent, "category", ("name", category));
        if (dataScheme != null || mimeType != null)
        {
            AxmlElement data = AddChild(intent, "data");
            if (dataScheme != null)
                SetAttribute(data, "scheme", dataScheme);
            if (mimeType != null)
                SetAttribute(data, "mimeType", mimeType);
        }
        return true;
    }

    /// <summary>
    /// Makes another app visible by package name (Android 11+ package visibility).
    /// </summary>
    /// <returns>false if it was already declared.</returns>
    public bool AddQueryPackage(string packageName)
    {
        if (Root.Children.Where(c => c.Name == "queries").Any(q => FindNamed(q, "package", packageName) != null))
            return false;

        AddChild(Queries, "package", ("name", packageName));
        return true;
    }

    private static bool QueryIntentMatches(AxmlElement intent, string action, string? scheme, string? mimeType, string[] categories)
    {
        string?[] DataValues(string attribute) =>
            intent.Children.Where(c => c.Name == "data").Select(c => GetAttribute(c, attribute) as string).Where(v => v != null).ToArray();

        return SameValues(intent, "action", "name", [action])
            && SameValues(intent, "category", "name", categories)
            && DataValues("scheme").SequenceEqual(scheme == null ? [] : [scheme])
            && DataValues("mimeType").SequenceEqual(mimeType == null ? [] : [mimeType]);
    }

    /// <summary>
    /// Whether the &lt;<paramref name="tag"/>&gt; children of <paramref name="parent"/> are exactly <paramref name="expected"/>
    /// (any order), each having only that one attribute.
    /// </summary>
    private static bool SameValues(AxmlElement parent, string tag, string attribute, string[] expected)
    {
        AxmlElement[] children = parent.Children.Where(c => c.Name == tag).ToArray();
        return children.All(c => c.Attributes.Count == 1)
            && children.Select(c => GetAttribute(c, attribute) as string).Order().SequenceEqual(expected.Order());
    }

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
    public AxmlElement? LauncherActivity => Activities.FirstOrDefault(a => FindLauncherFilter(a) != null);

    public const string QuestVrCategory = "com.oculus.intent.category.VR";

    /// <summary>
    /// Activities with Quest's VR intent category (the immersive ones). Empty for phone apps.
    /// </summary>
    public IEnumerable<AxmlElement> VrActivities => Activities.Where(a => a.Children.Any(f => f.Name == "intent-filter"
        && f.Children.Any(c => c.Name == "category" && GetAttribute(c, "name") as string == QuestVrCategory)));

    /// <summary>
    /// Whether this is a Quest VR app (it has an activity with the VR category).
    /// </summary>
    public bool IsQuestVrApp => VrActivities.Any();

    /// <summary>
    /// The activity, service, receiver or provider named <paramref name="name"/> (full or ".Relative" to the package), or null.
    /// </summary>
    public AxmlElement? FindComponent(string name)
    {
        string full = ResolveClassName(name);
        return Application.Children.FirstOrDefault(c => c.Name is "activity" or "activity-alias" or "service" or "receiver" or "provider"
            && GetAttribute(c, "name") is string n && ResolveClassName(n) == full);
    }

    /// <summary>
    /// Declares an activity. The class has to exist in the APK's code (e.g. a dex the plugin adds).
    /// If it is already declared, the existing element is returned with <paramref name="attributes"/> applied.
    /// </summary>
    /// <param name="name">Full class name, or ".Relative" to the package.</param>
    /// <param name="exported">Whether other apps (and the launcher) may start it.</param>
    /// <param name="attributes">More android: attributes, e.g. ("theme", ...), ("screenOrientation", 0), ("configChanges", 0x40003fff).</param>
    public AxmlElement AddActivity(string name, bool exported = false, params (string Name, object Value)[] attributes) =>
        AddComponent("activity", name, exported, attributes);

    /// <inheritdoc cref="AddActivity"/>
    public AxmlElement AddService(string name, bool exported = false, params (string Name, object Value)[] attributes) =>
        AddComponent("service", name, exported, attributes);

    /// <inheritdoc cref="AddActivity"/>
    public AxmlElement AddReceiver(string name, bool exported = false, params (string Name, object Value)[] attributes) =>
        AddComponent("receiver", name, exported, attributes);

    /// <summary>
    /// Declares a component of any kind (&lt;activity&gt;, &lt;service&gt;, &lt;receiver&gt;, &lt;provider&gt;, ...).
    /// </summary>
    public AxmlElement AddComponent(string tag, string name, bool exported = false, params (string Name, object Value)[] attributes)
    {
        AxmlElement element = FindComponent(name) is AxmlElement existing && existing.Name == tag
            ? existing
            : AddChild(Application, tag, ("name", name));

        SetAttribute(element, "exported", exported);
        foreach ((string attribute, object value) in attributes)
            SetAttribute(element, attribute, value);
        return element;
    }

    public bool RemoveComponent(string name) => Application.Children.Remove(FindComponent(name)!);

    /// <summary>
    /// Adds an &lt;intent-filter&gt; to the component named <paramref name="componentName"/> (full or ".Relative").
    /// If it already has one with the same actions, categories and schemes, that one is returned instead.
    /// </summary>
    /// <exception cref="ArgumentException">No component with that name is declared.</exception>
    public AxmlElement AddIntentFilter(string componentName, string[] actions, string[]? categories = null, string[]? dataSchemes = null) =>
        AddIntentFilter(FindComponent(componentName) ?? throw new ArgumentException($"{componentName} is not declared in the manifest.", nameof(componentName)),
            actions, categories, dataSchemes);

    /// <summary>
    /// Adds an &lt;intent-filter&gt; to a component.
    /// If it already has one with the same actions, categories and schemes, that one is returned instead.
    /// </summary>
    /// <param name="dataSchemes">Optional &lt;data android:scheme&gt; entries, e.g. "https" for links.</param>
    public static AxmlElement AddIntentFilter(AxmlElement component, string[] actions, string[]? categories = null, string[]? dataSchemes = null)
    {
        AxmlElement? existing = component.Children.FirstOrDefault(f => f.Name == "intent-filter"
            && SameValues(f, "action", "name", actions)
            && SameValues(f, "category", "name", categories ?? [])
            && SameValues(f, "data", "scheme", dataSchemes ?? []));
        if (existing != null)
            return existing;

        AxmlElement filter = AddChild(component, "intent-filter");
        foreach (string action in actions)
            AddChild(filter, "action", ("name", action));
        foreach (string category in categories ?? [])
            AddChild(filter, "category", ("name", category));
        foreach (string scheme in dataSchemes ?? [])
            AddChild(filter, "data", ("scheme", scheme));
        return filter;
    }

    /// <summary>
    /// Makes <paramref name="activity"/> the one the launcher starts, by moving the current launcher intent filter to it
    /// (which keeps extra categories such as Quest's VR category). The old activity stays declared, so the new one
    /// can start it. A new launcher activity must be exported.
    /// </summary>
    public void SetLauncherActivity(AxmlElement activity)
    {
        AxmlElement? current = LauncherActivity;
        if (current == activity)
            return;

        AxmlElement filter;
        if (current != null)
        {
            filter = FindLauncherFilter(current)!;
            current.Children.Remove(filter);
        }
        else
        {
            filter = new AxmlElement("intent-filter");
            AddChild(filter, "action", ("name", "android.intent.action.MAIN"));
            AddChild(filter, "category", ("name", "android.intent.category.LAUNCHER"));
        }

        activity.Children.Add(filter);
        SetAttribute(activity, "exported", true);
    }

    private string ResolveClassName(string name) => name.StartsWith('.') ? PackageName + name : name;

    private static AxmlElement? FindLauncherFilter(AxmlElement activity) =>
        activity.Children.Where(c => c.Name == "intent-filter").FirstOrDefault(filter =>
            filter.Children.Any(c => c.Name == "action" && GetAttribute(c, "name") as string == "android.intent.action.MAIN") &&
            filter.Children.Any(c => c.Name == "category" && GetAttribute(c, "name") is "android.intent.category.LAUNCHER"
                or "android.intent.category.LEANBACK_LAUNCHER" or "android.intent.category.INFO"));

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
        int? id = existing?.ResourceId ?? AndroidAttributes.GetId(name)
            ?? throw new ArgumentException($"android:{name} is not a known Android attribute.", nameof(name));

        // The public constructor leaves references untyped, which saves as an invalid type
        AxmlAttribute attribute = value is WrappedValue { Type: WrappedValueType.Reference }
            ? new AxmlAttribute(name, AndroidNamespace, id, value, AttributeType.Reference)
            : new AxmlAttribute(name, AndroidNamespace, id, value);

        if (existing != null)
            element.Attributes[element.Attributes.IndexOf(existing)] = attribute;
        else
            element.Attributes.Add(attribute);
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

    /// <summary>
    /// A resource reference value (what "@style/..." or "@android:style/..." compile to), for attributes like theme.
    /// To reuse one of the game's resources, pass a value read with <see cref="GetAttribute"/> instead.
    /// </summary>
    public static WrappedValue Reference(int resourceId) => new(WrappedValueType.Reference, null, resourceId);

    private static AxmlAttribute? FindAttribute(AxmlElement element, string name) =>
        element.Attributes.FirstOrDefault(a => a.Name == name && a.Namespace == AndroidNamespace);

    private static AxmlElement? FindNamed(AxmlElement parent, string tag, string name) =>
        parent.Children.FirstOrDefault(c => c.Name == tag && GetAttribute(c, "name") as string == name);

    private static IEnumerable<string> Named(AxmlElement parent, string tag) =>
        parent.Children.Where(c => c.Name == tag).Select(c => GetAttribute(c, "name")).OfType<string>();
}
