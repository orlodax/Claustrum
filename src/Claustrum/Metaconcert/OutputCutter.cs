using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>
/// What a member's answer became: its pieces, the ones it did not write, the headings whose text went to nobody, and the pieces that lost
/// their end to a line that looked like the start of another section.
/// </summary>
internal sealed record CutOutput(Dictionary<string, string> Pieces, string[] Missing, string[] Unrouted, string[] CutShort);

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
                ? new CutOutput(new Dictionary<string, string>(StringComparer.Ordinal) { [only] = whole }, [], [], [])
                : new CutOutput([], [only], [], []);
        }

        List<string> unrouted = [];
        HashSet<string> cutShort = new(StringComparer.Ordinal);
        Dictionary<string, string> sections = SectionsIn(member, answer, unrouted, cutShort);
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
        return new CutOutput(pieces, [.. member.Produces.Where(name => !pieces.ContainsKey(name))], [.. unrouted], [.. cutShort]);
    }

    private static Dictionary<string, string> SectionsIn(MemberFile member, string answer, List<string> unrouted, HashSet<string> cutShort)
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
                if (start is { Sure: true } && !IsSamePiece(start.Name) && !IsWrittenBefore(start.Name))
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

            if (start is null || IsText(start))
            {
                text.Append(line).Append('\n');
                continue;
            }

            if (start.Sure)
                RefuseStart(start.Name);
            else if (IsHeld(start.Name) && !sections.ContainsKey(start.Name))
                throw new MetaconcertException($"{member.Name} wrote {start.Name} in a way that may or may not start its section, and what it holds must not be lost");
            else
            {
                unrouted.Add(start.Name);
                if (current is not null && PieceOf(member, current) is { } piece && member.Headings.Contains(start.Name))
                    cutShort.Add(piece);
            }

            Close();
            current = start.Sure ? start.Name : null;
            if (start.Opening.Length > 0)
                text.Append(start.Opening).Append('\n');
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

        // Talk about a section and not its start. In a held one everything that is not a sure start stays, since it goes to no member there.
        bool IsText(SectionLine line) =>
            (!line.Sure && (IsHeld(current) || (!line.AtFormatLevel && IsSamePiece(line.Name))))
            || (!line.AtFormatLevel && (line.Name == current || IsWrittenBefore(line.Name)));

        bool IsSamePiece(string name) =>
            name == current || (current is not null && PieceOf(member, name) is { } piece && piece == PieceOf(member, current));

        // `**PROBLEM**: no` under CHANGED. Not for a held name: what follows it could be more of the same.
        bool IsWrittenBefore(string name) =>
            sections.ContainsKey(name) && !IsHeld(name) && (current is null || PlaceOf(member, current) > PlaceOf(member, name));

        bool IsHeld(string? name) => name is not null && PieceOf(member, name) is { } piece && HeldPieces.Contains(piece);

        void RefuseStart(string name)
        {
            if (name == current || sections.ContainsKey(name))
                throw new MetaconcertException($"{member.Name} wrote the section {name} twice, so it cannot be told which one is the piece");
            if (IsHeld(current) && PlaceOf(member, name) < PlaceOf(member, current!))
                throw new MetaconcertException($"{member.Name} went back to {name} inside {current}, so it cannot be told which of the two the text is");
        }
    }

    // A piece whose section is nowhere may have been written under a heading nobody recognised, and then its text is the end of the section
    // above the gap. One missing at the end is a member that stopped there, and a section of one line hides nothing. A held piece has no such
    // excuse: it is looked for in every section, and an empty one is a missing one.
    private static void RefuseGaps(MemberFile member, Dictionary<string, string> sections)
    {
        string[] written = [.. sections.Keys];
        foreach ((string piece, string[] names) in member.Sections)
        {
            bool held = HeldPieces.Contains(piece);
            int place = names.Select(name => PlaceOf(member, name)).Where(index => index >= 0).DefaultIfEmpty(-1).Min();
            if (place < 0 || names.Any(name => sections.TryGetValue(name, out string? text) && (!held || text.Trim().Length > 0)))
                continue;

            int next = Array.FindIndex(written, name => PlaceOf(member, name) > place);
            string[] above = held ? [.. written.Except(names)] : next > 0 ? [written[next - 1]] : [];
            string? hiding = above.FirstOrDefault(name => PieceOf(member, name) is not null && sections[name].Split('\n').Count(line => line.Trim().Length > 0) > 1);
            if (hiding is not null)
                throw new MetaconcertException($"{member.Name} wrote {hiding} and no section {member.Headings[place]}, whose text may be in it under another heading");
        }
    }

    private static int PlaceOf(MemberFile member, string section) => Array.IndexOf(member.Headings, section);

    private static string? PieceOf(MemberFile member, string section) =>
        member.Sections.Where(entry => entry.Value.Contains(section, StringComparer.Ordinal)).Select(entry => entry.Key).FirstOrDefault();

    // CommonMark's fences, which a list item or a quotation may hold too. Backticks after the opening ones make it inline code.
    [GeneratedRegex(@"^[ \t]*(?>(?:(?:[-+*>]|[0-9]{1,9}[.)])[ \t]*)*)(?<fence>`{3,}(?=[^`]*$)|~{3,})")]
    private static partial Regex FenceStart();

    [GeneratedRegex(@"^[ \t>]*(?<fence>`{3,}|~{3,})[ \t]*$")]
    private static partial Regex FenceEnd();
}
