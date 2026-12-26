using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>What a member's answer became: its pieces, the ones it did not write, and the headings that belong to no piece.</summary>
internal sealed record CutOutput(Dictionary<string, string> Pieces, string[] Missing, string[] Unrouted);

// Cuts an answer at its headings and copies what is between them, byte for byte. When in doubt a passage goes to nobody: text under a
// heading that belongs to no piece, or before the first one, is only ever in the raw answer. A name written twice is refused, not merged:
// which of the two is the piece is a judgement, and guessing wrong hands a reader what it must not see.
internal static partial class OutputCutter
{
    public static CutOutput Cut(MemberFile member, string answer)
    {
        // One piece is the whole answer: there is nothing to keep apart.
        if (member.Produces is [string only])
            return new CutOutput(answer.Trim().Length > 0 ? new Dictionary<string, string>(StringComparer.Ordinal) { [only] = answer.Trim() } : [], answer.Trim().Length > 0 ? [] : [only], []);

        Dictionary<string, string> sections = SectionsIn(member, answer);
        Dictionary<string, string> pieces = new(StringComparer.Ordinal);
        foreach ((string piece, string[] names) in member.Sections)
        {
            string[] present = [.. names.Where(sections.ContainsKey)];
            if (present.Length == 0)
                continue;

            // Several sections keep their headings, one alone does not need it: the piece's own name says what it is.
            pieces[piece] = names.Length == 1 ? sections[present[0]] : string.Join("\n\n", present.Select(name => $"### {name}\n{sections[name]}"));
        }

        HashSet<string> routed = [.. member.Sections.Values.SelectMany(names => names)];
        return new CutOutput(pieces, [.. member.Produces.Where(name => !pieces.ContainsKey(name))], [.. sections.Keys.Where(name => !routed.Contains(name))]);
    }

    private static Dictionary<string, string> SectionsIn(MemberFile member, string answer)
    {
        Dictionary<string, string> sections = new(StringComparer.Ordinal);
        string? current = null;
        StringBuilder text = new();
        string? fence = null;

        foreach (string line in answer.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Fence().Match(line) is { Success: true } mark)
            {
                string found = mark.Groups["fence"].Value;
                bool closes = fence is not null && found.StartsWith(fence, StringComparison.Ordinal) && mark.Groups["info"].Value.Trim().Length == 0;
                fence = fence is null ? found : closes ? null : fence;
            }

            if (fence is null && HeadingIn(member, line) is { } name)
            {
                Close();
                if (sections.ContainsKey(name))
                    throw new MetaconcertException($"{member.Name} wrote the section {name} twice, so it cannot be told which one is the piece");
                current = name;
            }
            else
                text.Append(line).Append('\n');
        }

        // Everything after a fence left open looks like quoted text, the next sections' headings included.
        if (fence is not null)
            throw new MetaconcertException($"{member.Name} left a code block open, so its sections cannot be told apart");

        Close();
        return sections;

        void Close()
        {
            if (current is not null)
                sections[current] = text.ToString().Trim('\n');
            text.Clear();
        }
    }

    // A declared name starts its section at any heading level and as a bold line of its own: a model that writes `## IDEA` for `### IDEA` must
    // not have the idea read as part of the section above. A name nobody declared starts one only at the format's own level or higher.
    private static string? HeadingIn(MemberFile member, string line)
    {
        Match match = HeadingLine().Match(line);
        if (!match.Success)
            return null;

        string name = SectionName.Normalise(match.Groups["name"].Value);
        return member.Headings.Contains(name, StringComparer.Ordinal) || match.Groups["marks"].Value.Length is > 0 and <= 3 ? name : null;
    }

    [GeneratedRegex(@"^ {0,3}(?:(?<marks>#{1,6})[ \t]+(?<name>.+?)|\*\*(?<name>[^*]+)\*\*:?)[ \t]*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}|~{3,})(?<info>.*)$")]
    private static partial Regex Fence();
}
