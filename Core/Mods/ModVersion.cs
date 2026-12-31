using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// Loose version comparison: only the numbers count, missing ones are 0, and a leading "v" is ignored.
/// </summary>
public static partial class ModVersion
{
    public static int Compare(string a, string b)
    {
        long[] left = Numbers(a), right = Numbers(b);
        for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            int result = left.ElementAtOrDefault(i).CompareTo(right.ElementAtOrDefault(i));
            if (result != 0)
                return result;
        }
        return 0;
    }

    /// <param name="range">Space-separated conditions that all have to hold: "1.2", "&gt;=1.2 &lt;1.4".</param>
    public static bool Matches(string version, string range)
    {
        MatchCollection conditions = ConditionRegex().Matches(range);
        return conditions.Count > 0 && conditions.All(condition =>
        {
            int order = Compare(version, condition.Groups[2].Value);
            return condition.Groups[1].Value switch
            {
                ">=" => order >= 0,
                "<=" => order <= 0,
                ">" => order > 0,
                "<" => order < 0,
                _ => order == 0,
            };
        });
    }

    private static long[] Numbers(string version) =>
        NumberRegex().Matches(version).Select(m => long.TryParse(m.Value, out long value) ? value : long.MaxValue).ToArray();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(>=|<=|>|<|=)?\s*(v?\d[^\s<>=]*)")]
    private static partial Regex ConditionRegex();
}
