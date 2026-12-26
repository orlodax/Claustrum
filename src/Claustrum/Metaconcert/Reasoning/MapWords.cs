using System.Text.Json;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>
/// The fixed sentences of the map and the report, from <c>metaconcert/map/words.json</c>: Italian and English, the two languages the page itself
/// speaks. <see cref="Author"/> replaces the ones that say "you" when the text is somebody else's.
/// </summary>
internal sealed partial record MapWords(
    string Problem,
    string Idea,
    string Start,
    string Covered,
    string Left,
    string Right,
    string Absent,
    string Agent,
    string Touched,
    string Bends,
    string Facts,
    string Other,
    string Must,
    string None,
    string Same,
    string Close,
    Dictionary<string, string> Missing,
    string Unread,
    string Clipped,
    string Leaked,
    string Uncheckable,
    string Unchecked,
    string Norepo,
    string Undrawn,
    string Noidea,
    MapWordsForAuthor Author)
{
    public const string English = "en";

    public static MapWords In(string language, bool notMine)
    {
        Dictionary<string, MapWords> all = JsonSerializer.Deserialize(MemberLibrary.ReadShipped("map/words.json"), MetaconcertJsonContext.Default.DictionaryStringMapWords)
            ?? throw new MetaconcertException("the map's sentences are not built into this binary");
        MapWords words = all[language];
        return notMine ? words with { Left = words.Author.Left, Absent = words.Author.Absent, Touched = words.Author.Touched } : words;
    }

    /// <summary>
    /// The language of the headings: the one asked for when it is one of the two, else English; with nothing asked for, the one of <paramref name="written"/>.
    /// </summary>
    public static string LanguageOf(string? asked, string written) => Asked(asked) switch
    {
        "it" or "ita" or "italian" or "italiano" => "it",
        null => ItalianWord().Count(written) > EnglishWord().Count(written) ? "it" : English,
        _ => English,
    };

    /// <summary>What was asked for without its region: <c>it-IT</c> is <c>it</c>.</summary>
    public static string? Asked(string? language) => language?.Trim().ToLowerInvariant().Split('-', '_')[0];

    // Words that only one of the two has: "a", "come" and "per" are both.
    [GeneratedRegex(@"\b(?:il|lo|gli|che|di|del|della|un|una|non|è|perché|sono|con|si|nel|alla)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ItalianWord();

    [GeneratedRegex(@"\b(?:the|of|and|to|is|are|that|not|with|for|it|be|this|from|they|would)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnglishWord();
}
