using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>A passage of a withheld piece found word for word in one that is being sent: which, where, and how long. Never the words.</summary>
internal sealed record CopiedPassage(string Withheld, string SentIn, int Words);

// The check on the way out. It finds copies, not paraphrases: a sentence that gives the answer away in other words passes, and the
// receipt must not be read as saying otherwise. Case, accents, punctuation and line breaks are ignored.
internal static partial class CopyCheck
{
    // Eight words in a row are not a coincidence between two texts about the same thing; a shorter sentence counts only when copied whole.
    private const int Window = 8;
    private const int ShortestSentence = 5;

    // How many places of one window are measured. More only make the reported length less exact, never a copy missed.
    private const int PlacesPerWindow = 16;

    // string.Normalize does nothing under InvariantGlobalization, so an accent is dropped however it is written. A plain letter, then its others.
    private static readonly Dictionary<char, char> plain = new[]
        {
            "aàáâãäåāăą", "cçćĉċč", "dď", "eèéêëēĕėęě", "gĝğġģ", "hĥ", "iìíîïĩīĭį", "jĵ", "kķ", "lĺļľ", "nñńņň", "oòóôõöōŏő", "rŕŗř", "sśŝşšș",
            "tţťț", "uùúûüũūŭůűų", "wŵ", "yýÿŷ", "zźżž",
        }
        .SelectMany(letters => letters.Skip(1).Select(accented => (accented, letters[0])))
        .ToDictionary(pair => pair.accented, pair => pair.Item2);

    public static CopiedPassage? Find(string withheldName, string withheld, string sentName, string sent)
    {
        string[] shown = Words(sent);
        int longest = Math.Max(LongestRun(Words(withheld), shown), LongestSentence(withheld, shown));
        return longest == 0 ? null : new CopiedPassage(withheldName, sentName, longest);
    }

    // Everything of `sent` that Find counts, in its own spelling: for the person, who alone may let it through. Never for a receipt.
    public static string[] Passages(string withheld, string sent)
    {
        Match[] places = [.. Word().Matches(sent).Cast<Match>()];
        string[] shown = [.. places.Select(match => Folded(match.Value))];
        string[] hidden = Words(withheld);
        bool[] copied = new bool[shown.Length];

        HashSet<string> windows = [.. Enumerable.Range(0, Math.Max(0, hidden.Length - Window + 1)).Select(at => Joined(hidden, at, Window))];
        for (int at = 0; at + Window <= shown.Length; at++)
            if (windows.Contains(Joined(shown, at, Window)))
                Array.Fill(copied, true, at, Window);

        foreach (string[] sentence in ShortSentences(withheld))
        {
            string whole = Joined(sentence, 0, sentence.Length);
            for (int at = 0; at + sentence.Length <= shown.Length; at++)
                if (Joined(shown, at, sentence.Length) == whole)
                    Array.Fill(copied, true, at, sentence.Length);
        }

        List<string> passages = [];
        for (int start = 0; start < shown.Length; start++)
        {
            if (!copied[start])
                continue;

            int end = start;
            while (end + 1 < shown.Length && copied[end + 1])
                end++;
            passages.Add(sent[places[start].Index..(places[end].Index + places[end].Length)]);
            start = end;
        }

        return [.. passages.Distinct(StringComparer.Ordinal)];
    }

    private static int LongestRun(string[] hidden, string[] shown)
    {
        Dictionary<string, List<int>> places = new(StringComparer.Ordinal);
        for (int at = 0; at + Window <= shown.Length; at++)
        {
            string window = Joined(shown, at, Window);
            if (!places.TryGetValue(window, out List<int>? found))
                places[window] = found = [];
            if (found.Count < PlacesPerWindow)
                found.Add(at);
        }

        int longest = 0;
        for (int start = 0; start + Window <= hidden.Length; start++)
        {
            foreach (int at in places.GetValueOrDefault(Joined(hidden, start, Window)) ?? [])
            {
                int length = Window;
                int room = Math.Min(hidden.Length - start, shown.Length - at);

                // Followed to its end only from its first word and only if it could be the longest: two equal texts must not cost their length squared.
                if (room > longest && (start == 0 || at == 0 || hidden[start - 1] != shown[at - 1]))
                    while (length < room && hidden[start + length] == shown[at + length])
                        length++;
                longest = Math.Max(longest, WordCount(hidden.AsSpan(start, length)));
            }
        }

        return longest >= Window ? longest : 0;
    }

    // A line break ends a list item and does not end a wrapped sentence, so both readings are tried.
    private static IEnumerable<string[]> ShortSentences(string withheld) =>
        Line().Split(withheld).Concat(Paragraph().Split(withheld))
            .Select(Words)
            .Where(words => WordCount(words) is >= ShortestSentence and < Window);

    private static int LongestSentence(string withheld, string[] shown)
    {
        int longest = 0;
        foreach (IGrouping<int, string[]> sentences in ShortSentences(withheld).GroupBy(words => words.Length))
        {
            HashSet<string> present = [.. Enumerable.Range(0, Math.Max(0, shown.Length - sentences.Key + 1)).Select(at => Joined(shown, at, sentences.Key))];
            foreach (string[] words in sentences.Where(words => present.Contains(Joined(words, 0, words.Length))))
                longest = Math.Max(longest, WordCount(words));
        }

        return longest;
    }

    private static string Joined(string[] words, int start, int count) => string.Join(' ', words, start, count);

    // Chinese and Japanese are written without spaces: each sign is an entry of its own, and two of them count as a word.
    private static int WordCount(ReadOnlySpan<string> words)
    {
        int halves = 0;
        foreach (string word in words)
            halves += word.Length == 1 && Sign().IsMatch(word) ? 1 : 2;
        return halves / 2;
    }

    private static string[] Words(string text) => [.. Word().Matches(text).Select(match => Folded(match.Value))];

    private static string Folded(string word) => string.Concat(Mark().Replace(word, "").ToLowerInvariant().Select(letter => plain.GetValueOrDefault(letter, letter)));

    // A path, an address, a time or an identifier is one word: two texts about the same line of code are not copies of each other.
    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]|"
        + @"(?:(?![\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}])[\p{L}\p{N}\p{M}])+(?:[/\\:.,@=#?&%+~_-]+(?:(?![\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}])[\p{L}\p{N}\p{M}])+)*")]
    private static partial Regex Word();

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]")]
    private static partial Regex Sign();

    [GeneratedRegex(@"\p{M}")]
    private static partial Regex Mark();

    // Quotation marks end a sentence too: a quoted hunch is one, whatever is said around it.
    [GeneratedRegex(@"(?:[.;:!?](?=\s|$)|[\n""“”«»()。！？；：「」『』])+")]
    private static partial Regex Line();

    [GeneratedRegex(@"\n\s*\n|(?:[.;:!?](?=\s|$)|[""“”«»()。！？；：「」『』])+")]
    private static partial Regex Paragraph();
}
