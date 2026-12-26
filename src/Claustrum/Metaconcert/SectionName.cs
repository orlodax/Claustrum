using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// One spelling for a section's name, so `### QUARANTINED (withheld ...)`, `## Quarantined:` and `**QUARANTINED**` are the same section and
// a piece called `model-delta` finds `### MODEL-DELTA`.
internal static partial class SectionName
{
    public static string Normalise(string heading)
    {
        string name = Parenthetical().Replace(heading, "").Trim(' ', '\t', '*', '_', '`', ':', '.', '#');
        return Gaps().Replace(name, " ").ToUpperInvariant();
    }

    [GeneratedRegex(@"\s*\([^)]*\)\s*$")]
    private static partial Regex Parenthetical();

    [GeneratedRegex(@"[\s\-_]+")]
    private static partial Regex Gaps();
}
