using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Which of the two outcomes of a pre-registered test rules the hypothesis out, as its author wrote before any result. The program decides
// by this who was right, so a map that does not say it plainly is one that cannot be run: nothing here guesses.
internal static partial class OutcomeMap
{
    /// <summary>True when P kills and Q stands, false for the other way round, null when the field does not say exactly that.</summary>
    public static bool? PKills(string outcome)
    {
        Dictionary<string, string> entries = new(StringComparer.Ordinal);
        string? label = null;
        foreach (string line in Inline().Replace(outcome.ReplaceLineEndings("\n"), "\n").Split('\n'))
        {
            if (Entry().Match(line) is { Success: true } entry)
            {
                label = entry.Groups["label"].Value;
                if (!entries.TryAdd(label, entry.Groups["rest"].Value))
                    return null;
            }
            else if (label is not null)
                entries[label] = $"{entries[label]} {line.Trim()}";
        }

        return entries.Count == 2 && Verdict(entries.GetValueOrDefault("P")) is { } p && Verdict(entries.GetValueOrDefault("Q")) is { } q && p != q
            ? p
            : null;
    }

    // True for `kills`. The word that ends the entry, or the only one of the two it holds.
    private static bool? Verdict(string? entry)
    {
        if (entry is null)
            return null;
        if (Closing().Match(entry.TrimEnd()) is { Success: true } closing)
            return closing.Groups["verdict"].Value.Equals("kills", StringComparison.OrdinalIgnoreCase);

        string[] said = [.. Word().Matches(entry).Select(match => match.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal)];
        return said is [string one] ? one == "kills" : null;
    }

    // `P: x - kills; Q: y - stands` on one line.
    [GeneratedRegex(@"(?<=[;|.])[ \t]+(?=[`*_]*[PQ][`*_]*[ \t]*:)")]
    private static partial Regex Inline();

    [GeneratedRegex(@"^[ \t]*(?:[-+*][ \t]+)?[`*_ ]*(?<label>[PQ])[`*_ ]*[:=\-–—](?<rest>.*)$")]
    private static partial Regex Entry();

    [GeneratedRegex(@"[-–—:,;(>][ \t]*[`*_]*(?<verdict>kills|stands)[`*_]*[ \t.;)]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Closing();

    [GeneratedRegex(@"\b(?:kills|stands)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Word();
}
