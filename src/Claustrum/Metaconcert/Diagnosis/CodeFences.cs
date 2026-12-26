using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Which lines of an answer are inside a code block, read line by line: a command's output may hold what looks like a heading or a label.
internal sealed partial class CodeFences
{
    private string? open;

    /// <summary>Whether <paramref name="line"/> is read as structure: false once inside a block, its closing line included.</summary>
    public bool Outside(string line)
    {
        if (open is null)
        {
            // The opening line is still structure: `- Test: ```bash` is a label and opens a block.
            if (Opening().Match(line) is { Success: true } opening)
                open = opening.Groups["fence"].Value;
            return true;
        }

        if (Closing().Match(line) is { Success: true } closing && closing.Groups["fence"].Value.StartsWith(open, StringComparison.Ordinal))
            open = null;
        return false;
    }

    [GeneratedRegex(@"^(?:[ \t>]*(?:(?:[-+*]|[0-9]{1,9}[.)])[ \t]+)*|.*:[ \t]*(?:\*\*)?[ \t]*)(?<fence>`{3,}|~{3,})[^`]*$")]
    private static partial Regex Opening();

    [GeneratedRegex(@"^[ \t>]*(?<fence>`{3,}|~{3,})[ \t]*$")]
    private static partial Regex Closing();
}
