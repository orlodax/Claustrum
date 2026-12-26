using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// "I don't know" is a complete answer to both questions a diagnosis starts with, and it is not a hunch to compare anything with.
internal static partial class PersonsWords
{
    public static bool Say(string? answer) => !string.IsNullOrWhiteSpace(answer) && !NoAnswer().IsMatch(answer.Trim());

    [GeneratedRegex(@"^(?:i\s+(?:do\s*not|don['’]?t)\s+know|i\s+have\s+no\s+idea|no\s+idea|idk|dunno|none|no|unknown|non\s+lo\s+so|boh)\s*[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex NoAnswer();
}
