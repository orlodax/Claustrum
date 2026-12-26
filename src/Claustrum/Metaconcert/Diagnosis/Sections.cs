using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The text under a heading of a member's answer, for the program and the person. Never for another member: what a member is handed is
// cut by OutputCutter, which gives a doubtful passage to nobody.
internal static partial class Sections
{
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
            if (fences.Outside(line) && Heading().Match(line) is { Success: true } heading)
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

    /// <summary>The first word of the first line that says something, without its emphasis; empty when there is none.</summary>
    public static string FirstWord(string? text)
    {
        string line = (text ?? "").Split('\n').Select(line => line.Trim(' ', '\t', '*', '_', '`', '>', '-', '#')).FirstOrDefault(line => line.Length > 0) ?? "";
        return line.Split(' ', 2)[0].TrimEnd('.', ',', ':', ';', '*', '_', '`', ')');
    }

    [GeneratedRegex(@"^ {0,3}(?:(?<marks>#{1,6})[ \t]*(?<name>[^#\n].*?)|\*\*(?<name>[^*]+)\*\*[ \t]*:?)[ \t]*$")]
    private static partial Regex Heading();
}
