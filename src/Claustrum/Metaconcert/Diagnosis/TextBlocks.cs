namespace Claustrum.Metaconcert;

// Members' and the person's words as they are shown in a text for the person: indented, whole, and never mistaken for the program's own.
internal static class TextBlocks
{
    private const string Indent = "    ";

    public static string Quoted(string text)
    {
        return string.Join('\n', text.ReplaceLineEndings("\n").Trim('\n').Split('\n').Select(line => line.Length == 0 ? "" : Indent + line));
    }

    /// <summary>A text of several lines that starts beside words of the program: its later lines indented under them.</summary>
    public static string Hanging(string text) => text.ReplaceLineEndings("\n").Replace("\n", $"\n{Indent}", StringComparison.Ordinal);

    /// <summary>The first <paramref name="limit"/> characters, saying where the rest is when there is more.</summary>
    public static string Capped(string text, int limit, string restIn)
    {
        return text.Length <= limit ? text : $"{text[..limit]}\n[{text.Length - limit} more characters in {restIn}]";
    }
}
