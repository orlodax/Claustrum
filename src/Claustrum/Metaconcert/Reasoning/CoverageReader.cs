using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Reads the comparer's blocks: `#### E1 touched human`, then the quotes.
internal static partial class CoverageReader
{
    public static Dictionary<string, Coverage> Read(string answer)
    {
        Dictionary<string, Coverage> coverage = new(StringComparer.Ordinal);
        string text = answer.ReplaceLineEndings("\n");
        Match[] headings = [.. Heading().Matches(text).AsEnumerable()];
        for (int index = 0; index < headings.Length; index++)
        {
            Match block = Block().Match(headings[index].Value.TrimStart(' ', '-', '+', '|'));
            if (!block.Success)
                continue;

            int start = headings[index].Index + headings[index].Length;
            int end = index + 1 < headings.Length ? headings[index + 1].Index : text.Length;
            Coverage found = new(block.Groups["label"].Value.ToLowerInvariant(), block.Groups["who"].Value.Equals("agent", StringComparison.OrdinalIgnoreCase), text[start..end].Trim());

            // Labelled twice, it keeps the label under which the person will look at it again.
            if (!coverage.TryAdd(block.Groups["id"].Value, found) && coverage[block.Groups["id"].Value].Label == "covered")
                coverage[block.Groups["id"].Value] = found;
        }

        return coverage;
    }

    [GeneratedRegex(@"^ {0,3}(?:#{1,6} +|(?:[-*+|] *)?(?:\*\*)?[A-Z][0-9]{1,2}\b\W{0,6}(?:absent|touched|covered)\b).*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[\s#*_`]*(?<id>[A-Z][0-9]{1,2})[\s*_`.,:|–—()\[\]-]+(?<label>absent|touched|covered)\b[\s*_`.,:–—()\[\]-]*(?:by +)?(?:the +)?(?<who>human|agent)?", RegexOptions.IgnoreCase)]
    private static partial Regex Block();
}
