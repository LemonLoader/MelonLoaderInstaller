using System;
using System.Collections.Generic;
using System.Globalization;

namespace MelonLoader.Installer.Core;

/// <summary>
/// Resource ids of Android's public manifest attributes (android:name, android:required, ...). Binary manifests
/// identify android: attributes by these ids, so new attributes need the right one or Android ignores them.
/// </summary>
public static partial class AndroidAttributes
{
    private static readonly Lazy<Dictionary<string, int>> _ids = new(Parse);

    /// <summary>
    /// The resource id of android:<paramref name="name"/>, or null if Android has no such public attribute.
    /// </summary>
    public static int? GetId(string name) => _ids.Value.TryGetValue(name, out int id) ? id : null;

    private static Dictionary<string, int> Parse()
    {
        Dictionary<string, int> ids = new(StringComparer.Ordinal);
        foreach (string pair in Table.Split(';'))
        {
            int separator = pair.IndexOf('=');
            ids[pair[..separator]] = int.Parse(pair[(separator + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return ids;
    }
}
