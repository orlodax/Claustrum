using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// "I don't know" is a complete answer to both questions a diagnosis starts with, and it is not a hunch to compare anything with. The whole
// answer has to say it: "not sure, maybe the cache" names a suspicion.
internal static partial class PersonsWords
{
    public static bool Say(string? answer) => !string.IsNullOrWhiteSpace(answer) && !NoAnswer().IsMatch(answer.Trim());

    [GeneratedRegex(@"^(?:(?:honestly|sorry|boh|mah)[,\s]+)?(?:"
        + @"(?:i\s+)?(?:really\s+)?(?:do\s*not|don['’]?t)\s+(?:really\s+)?know"
        + @"|(?:i(?:['’]?m|\s+am)\s+)?(?:really\s+)?(?:not\s+(?:really\s+)?(?:sure|certain)|unsure|uncertain)"
        + @"|(?:i\s+(?:have\s+)?)?(?:got\s+)?no\s+(?:idea|clue|guess)"
        + @"|(?:i\s+)?(?:can(?:no|['’])?t|couldn['’]?t)\s+(?:say|tell|guess)"
        + @"|hard\s+to\s+say|who\s+knows|not\s+a\s+clue|idk|dunno|none|no|nope|nothing|unknown|n/?a|\?+|-+"
        + @"|(?:non|no)\s+(?:lo\s+)?s[oé](?:\s+dire)?|non\s+saprei(?:\s+dire)?|non\s+(?:ne\s+)?ho\s+(?:idea|la\s+pi[uù]\s+pallida\s+idea)"
        + @"|non\s+(?:ne\s+)?sono\s+sicur[oa]|nessuna(?:\s+idea)?|niente|chi\s+lo\s+sa|boh|mah"
        + @")(?:[,\s]+(?:yet|really|honestly|sorry|ancora|davvero|proprio|boh))*\s*[.!…]*$", RegexOptions.IgnoreCase)]
    private static partial Regex NoAnswer();
}
