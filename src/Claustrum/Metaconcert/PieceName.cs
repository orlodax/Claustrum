using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The names of pieces and members come from member files, and each of them becomes a path.
internal static partial class PieceName
{
    public static bool IsValid(string name) => Pattern().IsMatch(name);

    public static string Checked(string name) =>
        IsValid(name) ? name : throw new MetaconcertException($"'{name}' is not a usable name (lower-case letters, digits and hyphens)");

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\z")]
    private static partial Regex Pattern();
}
