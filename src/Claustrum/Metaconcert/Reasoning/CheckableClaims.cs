using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>
/// The claims somebody other than the author could settle, from the splitter's tags: <see cref="Public"/> against sources, <see cref="Repository"/>
/// against code. A claim whose tag cannot be read counts as public: checking one too many costs less than telling the person there was nothing to check.
/// </summary>
internal sealed partial record CheckableClaims(string[] Public, string[] Repository)
{
    public static CheckableClaims Read(string claims)
    {
        List<string> publicly = [];
        List<string> inRepository = [];
        // Claims nobody numbered are one claim with no number.
        (string Id, int Start)[] items = [.. Item().Matches(claims).Select(match => (match.Groups["id"].Value, match.Index))];
        if (items.Length == 0 && SectionSays.Something(claims))
            items = [("", 0)];

        for (int index = 0; index < items.Length; index++)
        {
            (string id, int start) = items[index];
            string text = claims[start..(index + 1 < items.Length ? items[index + 1].Start : claims.Length)];
            string tags = string.Join(' ', Tag().Matches(text).Select(match => match.Value));
            if (Repo().IsMatch(tags))
                inRepository.Add(id);
            if (PublicTag().IsMatch(tags) || (!Repo().IsMatch(tags) && !Author().IsMatch(tags)))
                publicly.Add(id);
        }

        return new CheckableClaims([.. publicly], [.. inRepository]);
    }

    /// <summary>
    /// True when <paramref name="notChecked"/>, the checker's own list, holds a claim it could have settled. What only the author knows is always
    /// on that list and is no gap; words with no number in them are taken at their word.
    /// </summary>
    public bool AnyIn(string notChecked, bool repositoryNamed)
    {
        string[] listed = [.. Id().Matches(notChecked).Select(match => match.Value)];
        return listed.Length == 0
            ? SectionSays.Something(notChecked)
            : listed.Intersect(repositoryNamed ? [.. Public, .. Repository] : Public).Any();
    }

    [GeneratedRegex(@"^\W*(?<id>K[0-9]{1,3})\b", RegexOptions.Multiline)]
    private static partial Regex Item();

    [GeneratedRegex(@"\bK[0-9]{1,3}\b")]
    private static partial Regex Id();

    [GeneratedRegex(@"\[[^\[\]\n]*\]")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\brepo", RegexOptions.IgnoreCase)]
    private static partial Regex Repo();

    [GeneratedRegex(@"\bpub", RegexOptions.IgnoreCase)]
    private static partial Regex PublicTag();

    [GeneratedRegex(@"\baut", RegexOptions.IgnoreCase)]
    private static partial Regex Author();
}
