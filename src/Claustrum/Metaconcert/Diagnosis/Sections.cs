using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The text under a heading of a member's answer, for the program and the person. Never for another member: what a member is handed is
// cut by OutputCutter, which gives a doubtful passage to nobody.
internal static partial class Sections
{
    // What a member answers with where the program reads one word.
    private static readonly HashSet<string> answers =
        new(["P", "Q", "NONE", "NOT-RUN", "HELD", "WRONG", "NOTHING", "N/A", "NESSUNO", "NESSUNA", "NIENTE", "NULLA"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Every section headed <paramref name="name"/> outside code blocks, in order. One ends at the next heading of its level or above.</summary>
    public static string[] All(string text, string name)
    {
        string wanted = SectionName.Normalise(name);
        List<string> found = [];
        List<string>? current = null;
        int level = 0;
        CodeFences fences = new();
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (fences.Outside(line) && Heading().Match(line) is { Success: true } heading && !IsSaid(heading, current))
            {
                int depth = heading.Groups["marks"] is { Success: true } marks ? marks.Length : 3;
                if (current is not null && depth <= level)
                    Close();

                // `### BRANCH MATCHED: P` says its first line in the heading.
                string[] parts = heading.Groups["name"].Value.Split(':', 2);
                if (current is null && SectionName.Normalise(parts[0]) == wanted)
                {
                    (current, level) = ([], depth);
                    if (parts.Length > 1 && parts[1].Trim(' ', '*') is { Length: > 0 } said)
                        current.Add(said);
                    continue;
                }
            }

            current?.Add(line);
        }

        Close();
        return [.. found];

        void Close()
        {
            if (current is not null)
                found.Add(string.Join('\n', current).Trim('\n'));
            current = null;
        }
    }

    public static string? Find(string text, string name) => All(text, name) is [string first, ..] ? first : null;

    /// <summary>
    /// The first line that says something, upper-cased, where it is one word; empty when there is none or it says more. For a
    /// verdict the program acts on: "P or Q cannot be told apart" is not P.
    /// </summary>
    public static string LoneWord(string? text)
    {
        string line = (text ?? "").Split('\n').Select(line => line.Trim(' ', '\t', '*', '_', '`', '>', '#', '-', '"', '\'', '.'))
            .FirstOrDefault(line => line.Length > 0) ?? "";
        return line.Contains(' ') ? "" : line.ToUpperInvariant();
    }

    /// <summary>The first word of the first line that says something, without its emphasis; empty when there is none.</summary>
    public static string FirstWord(string? text)
    {
        string line = (text ?? "").Split('\n').Select(line => line.Trim(' ', '\t', '*', '_', '`', '>', '-', '#')).FirstOrDefault(line => line.Length > 0) ?? "";
        return line.Split(' ', 2)[0].TrimEnd('.', ',', ':', ';', '*', '_', '`', ')');
    }

    // A line all in bold may be a heading or an answer: `**P**` is one, and so is a bold sentence that is the first thing in a section.
    private static bool IsSaid(Match heading, List<string>? section)
    {
        if (heading.Groups["marks"].Success)
            return false;

        string words = heading.Groups["name"].Value.Trim(' ', '.', ':', '`');
        return answers.Contains(words) || (section is not null && section.All(string.IsNullOrWhiteSpace) && words.Any(char.IsLower));
    }

    [GeneratedRegex(@"^ {0,3}(?:(?<marks>#{1,6})[ \t]*(?<name>[^#\n].*?)|\*\*(?<name>[^*]+)\*\*[ \t]*:?)[ \t]*$")]
    private static partial Regex Heading();
}
