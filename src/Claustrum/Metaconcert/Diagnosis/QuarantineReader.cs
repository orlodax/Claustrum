using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// What the report itself already claims: parts A and B of the observer's quarantine, which the person sees beside the hypotheses and no
// member ever does. Part C names no cause. Unreadable counts as a claim, so that the person is shown it and judges.
internal static partial class QuarantineReader
{
    public static string? Claims(string? quarantine)
    {
        if (string.IsNullOrWhiteSpace(quarantine))
            return null;

        List<(string Letter, List<string> Lines)> parts = [];
        foreach (string line in quarantine.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Label().Match(line) is { Success: true } label)
                parts.Add((label.Groups["letter"].Value, [SaidOnTheLine(label.Groups["rest"].Value)]));
            else if (parts.Count > 0)
                parts[^1].Lines.Add(line);
        }

        if (parts.Count == 0)
            return SectionSays.Something(quarantine) ? quarantine.Trim() : null;

        string[] claims = [.. parts
            .Where(part => part.Letter != "C" && Says(part.Lines))
            .Select(part => $"{(part.Letter == "A" ? "The reporter's own guess" : "Written there before")}:\n{string.Join('\n', part.Lines).Trim()}")];
        return claims.Length == 0 ? null : string.Join("\n\n", claims);
    }

    // `**A. Reporter's own instinct** - none`: what follows the part's title.
    private static string SaidOnTheLine(string title)
    {
        int bold = title.IndexOf("**", StringComparison.Ordinal);
        string said = bold >= 0 ? title[(bold + 2)..] : Title().Match(title) is { Success: true } after ? after.Groups["said"].Value : "";
        return said.TrimStart(' ', ':', '-', '–', '—', '.');
    }

    // Nothing only when all of it says so: "Nothing invalidates the cache" is a claim, and so is what follows a "None."
    private static bool Says(List<string> lines)
    {
        return lines.Select(line => line.Trim(' ', '\t', '*', '_', '`', '-', '•', '>', '(', ')')).Any(line => line.Length > 0 && !Nothing().IsMatch(line));
    }

    [GeneratedRegex(@"^[ \t]*(?:#{1,6}[ \t]*|[-+*][ \t]+)?(?:\*\*|__)?[ \t]*(?<letter>[ABC])[.)][ \t]+(?<rest>.*)$")]
    private static partial Regex Label();

    [GeneratedRegex(@"(?::|[ \t][-–—][ \t])(?<said>.*)$")]
    private static partial Regex Title();

    // A whole line that says there is none, with what an observer may add to say where.
    [GeneratedRegex(@"^(?:none|nothing|n/?a|absent|nil|empty|nessun[oaie]?|niente|nulla|not (?:present|stated|given|applicable|found|provided)"
        + @"|no (?:(?:prior|causal|third[- ]party|such) +)*(?:claims?|diagnos\w*|instinct|reporter|statements?|hypothes\w*|suspicions?))"
        + @"(?:[ ,]+(?:stated|given|found|present|identified|detected|made|recorded|provided|here|in (?:this|the) (?:report|source|material|document|invocation)))*"
        + @"[\s.!;:)]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Nothing();
}
