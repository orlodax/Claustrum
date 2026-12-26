using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Whether a section holds anything: a member writes "none" in the language of its findings.
internal static partial class SectionSays
{
    public static bool Something(string? section) => !Nothing().IsMatch(section ?? "");

    [GeneratedRegex(@"^\W*(?:(?:none|nothing|n/a|no|nessun[oaie]?|niente|nulla)\b\W*)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Nothing();
}
