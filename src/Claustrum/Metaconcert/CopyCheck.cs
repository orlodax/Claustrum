using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>A passage of a withheld piece found word for word in one that is being sent: which, where, and how long. Never the words.</summary>
internal sealed record CopiedPassage(string Withheld, string SentIn, int Words);

// The check on the way out. It finds copies, not paraphrases: a sentence that gives the answer away in other words passes, and the
// receipt must not be read as saying otherwise. Case, punctuation and line breaks are ignored.
internal static partial class CopyCheck
{
    // Eight words in a row are not a coincidence between two texts about the same thing; a shorter sentence counts only when copied whole.
    private const int Window = 8;
    private const int ShortestSentence = 5;

    public static CopiedPassage? Find(string withheldName, string withheld, string sentName, string sent)
    {
        string haystack = Spaced(Words(sent));
        int longest = Sentence().Split(withheld).Select(sentence => LongestCopy(Words(sentence), haystack)).DefaultIfEmpty(0).Max();
        return longest == 0 ? null : new CopiedPassage(withheldName, sentName, longest);
    }

    private static int LongestCopy(string[] words, string haystack)
    {
        if (words.Length < ShortestSentence)
            return 0;
        if (words.Length < Window)
            return haystack.Contains(Spaced(words), StringComparison.Ordinal) ? words.Length : 0;

        int longest = 0;
        for (int start = 0; start + Window <= words.Length; start++)
        {
            int length = Math.Max(Window, longest + 1);
            while (start + length <= words.Length && haystack.Contains(Spaced(words[start..(start + length)]), StringComparison.Ordinal))
                longest = length++;
        }

        return longest;
    }

    private static string Spaced(string[] words) => $" {string.Join(' ', words)} ";

    private static string[] Words(string text) => [.. Word().Matches(text).Select(match => match.Value.ToLowerInvariant())];

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    // Quotation marks end a sentence too: a quoted hunch is one, whatever is said around it.
    [GeneratedRegex(@"[\n.;:!?""“”«»()]+")]
    private static partial Regex Sentence();
}
