using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>What a member's answer became: its pieces, the ones it did not write, and the headings whose text went to nobody.</summary>
internal sealed record CutOutput(Dictionary<string, string> Pieces, string[] Missing, string[] Unrouted);

// Cuts an answer at its headings and copies what is between them, byte for byte. When in doubt a passage goes to nobody, and an answer
// whose structure is in doubt is refused whole: guessing wrong hands a reader what it must not see (NOTES.md "How an answer is cut").
internal static partial class OutputCutter
{
    public static CutOutput Cut(MemberFile member, string answer)
    {
        // No sections: the one piece is the whole answer, and there is nothing to keep apart.
        if (member.Sections.Count == 0)
        {
            string whole = answer.Trim();
            string only = member.Produces[0];
            return whole.Length > 0
                ? new CutOutput(new Dictionary<string, string>(StringComparer.Ordinal) { [only] = whole }, [], [])
                : new CutOutput([], [only], []);
        }

        List<string> unrouted = [];
        Dictionary<string, string> sections = SectionsIn(member, answer, unrouted);
        RefuseGaps(member, sections);

        Dictionary<string, string> pieces = new(StringComparer.Ordinal);
        foreach ((string piece, string[] names) in member.Sections)
        {
            string[] present = [.. names.Where(sections.ContainsKey)];
            if (present.Length == 0)
                continue;

            // Several sections keep their headings, one alone does not need it: the piece's own name says what it is.
            pieces[piece] = names.Length == 1 ? sections[present[0]] : string.Join("\n\n", present.Select(name => $"### {name}\n{sections[name]}"));
        }

        unrouted.AddRange(sections.Keys.Where(name => PieceOf(member, name) is null));
        return new CutOutput(pieces, [.. member.Produces.Where(name => !pieces.ContainsKey(name))], [.. unrouted]);
    }

    private static Dictionary<string, string> SectionsIn(MemberFile member, string answer, List<string> unrouted)
    {
        Dictionary<string, string> sections = new(StringComparer.Ordinal);
        string? current = null;
        StringBuilder text = new();
        string? fence = null;

        foreach (string line in answer.ReplaceLineEndings("\n").Split('\n'))
        {
            SectionLine? start = SectionLine.Read(member.Headings, line);
            if (fence is not null)
            {
                // Quoted, or the fences are not where they seem: only the member knows.
                if (start is { Sure: true } && !IsMention(start.Name))
                    throw new MetaconcertException($"{member.Name} wrote the heading {start.Name} inside a code block, so it cannot be told whether its section starts there");
                if (FenceEnd().Match(line) is { Success: true } end && end.Groups["fence"].Value.StartsWith(fence, StringComparison.Ordinal))
                    fence = null;
                start = null;
            }
            else if (FenceStart().Match(line) is { Success: true } opened)
            {
                fence = opened.Groups["fence"].Value;
                start = null;
            }

            if (start is null || (!start.Sure && !start.AtFormatLevel && IsMention(start.Name)))
            {
                text.Append(line).Append('\n');
                continue;
            }

            Close();
            if (start.Sure && sections.ContainsKey(start.Name))
                throw new MetaconcertException($"{member.Name} wrote the section {start.Name} twice, so it cannot be told which one is the piece");
            if (!start.Sure)
                unrouted.Add(start.Name);
            current = start.Sure ? start.Name : null;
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

        // Talk about a section and not its start: what follows stays in the same piece anyway, or that section is already written ("IDEA: no"
        // under CHANGED). A held one is never only mentioned.
        bool IsMention(string name)
        {
            string? piece = PieceOf(member, name);
            return name == current
                || (piece is not null && current is not null && piece == PieceOf(member, current))
                || (sections.ContainsKey(name) && !(piece is not null && HeldPieces.Contains(piece)));
        }
    }

    // A piece whose section is nowhere, although the format puts it before one that is there, was written under a heading nobody recognised: its
    // text is in the section above. For a held piece any other section is enough. One missing at the end is a member that stopped there.
    private static void RefuseGaps(MemberFile member, Dictionary<string, string> sections)
    {
        foreach ((string piece, string[] names) in member.Sections)
        {
            int place = names.Select(name => Array.IndexOf(member.Headings, name)).Where(index => index >= 0).DefaultIfEmpty(int.MaxValue).Min();
            if (place == int.MaxValue || names.Any(sections.ContainsKey))
                continue;

            string? written = member.Sections.Values.SelectMany(others => others)
                .FirstOrDefault(name => sections.ContainsKey(name) && (HeldPieces.Contains(piece) || Array.IndexOf(member.Headings, name) > place));
            if (written is not null)
                throw new MetaconcertException($"{member.Name} wrote {written} and no section {member.Headings[place]}, whose text may be under another heading");
        }
    }

    private static string? PieceOf(MemberFile member, string section) =>
        member.Sections.Where(entry => entry.Value.Contains(section, StringComparer.Ordinal)).Select(entry => entry.Key).FirstOrDefault();

    // CommonMark's fences, which a list item or a quotation may hold too. Backticks after the opening ones make it inline code.
    [GeneratedRegex(@"^[ \t]*(?>(?:(?:[-+*>]|[0-9]{1,9}[.)])[ \t]*)*)(?<fence>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex FenceStart();

    [GeneratedRegex(@"^[ \t>]*(?<fence>`{3,}|~{3,})[ \t]*$")]
    private static partial Regex FenceEnd();
}
