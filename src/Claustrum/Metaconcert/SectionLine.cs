using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>
/// A line that starts a section, or looks as if it did. <see cref="Sure"/>: a heading or a bold line of its own that is a declared name. Not
/// sure: the name with something else around it (<c>**IDEA:** 1. ...</c>, <c>- **IDEA**</c>, <c>IDEA:</c>), or a heading nobody declared.
/// <see cref="Opening"/> is what a heading says after its name: <c>### CONSTRAINTS: none stated</c>.
/// </summary>
internal sealed partial record SectionLine(string Name, bool Sure, bool AtFormatLevel, string Opening = "")
{
    // Null for text. NOTES.md "How an answer is cut" lists the spellings and why each is read as it is.
    public static SectionLine? Read(string[] declared, string line)
    {
        string plain = Blank().Replace(line, " ");
        Match parts = Parts().Match(plain);
        string rest = parts.Groups["rest"].Value;
        if (rest.Length == 0)
            return null;

        bool atFormatLevel = FormatLevel().IsMatch(plain);
        (string? name, int length) = DeclaredAt(declared, rest);
        // `**Status quo**` and `### Claims handling` are other names, not these with something added.
        if (name is null || LongerName().IsMatch(rest[length..]))
            return atFormatLevel ? new SectionLine(SectionName.Normalise(rest), Sure: false, atFormatLevel) : null;

        string lead = parts.Groups["lead"].Value;
        string tail = Tag().Replace(rest[length..], "");
        bool heading = HeadingMark().IsMatch(lead);
        string said = tail.Trim(' ', '*', '_', '`', '~', ':', '.', '#', '|', '-', '–', '—', '"');
        bool alone = Remark().IsMatch(said);
        if (heading && !InsideAnother().IsMatch(Tag().Replace(lead, "")))
        {
            if (alone)
                return new SectionLine(name, Sure: true, atFormatLevel);
            if (lead.Contains('#') && Announcement().IsMatch(tail))
                return new SectionLine(name, Sure: true, atFormatLevel, said);
        }

        // "Idea: ..." in a sentence's case is prose; "IDEA: ..." is the format's own spelling.
        bool announced = !rest[..length].Any(char.IsLower) && Announcement().IsMatch(tail);
        return heading || alone || announced ? new SectionLine(name, Sure: false, atFormatLevel) : null;
    }

    // The longest first, or OTHER IDEAS would be found by a shorter name it starts with.
    private static (string? Name, int Length) DeclaredAt(string[] declared, string rest)
    {
        foreach (string name in declared.OrderByDescending(name => name.Length))
        {
            string words = string.Join(@"[\s\-_]+", name.Split(' ').Select(Regex.Escape));
            Match match = Regex.Match(rest, $@"^{words}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success)
                return (name, match.Length);
        }

        return (null, 0);
    }

    // Spaces of every kind and the characters that show as nothing.
    [GeneratedRegex(@"[\s\u200B-\u200D\u2060\uFEFF]")]
    private static partial Regex Blank();

    // Whatever stands before the first word: marks, bullets, numbers, tags, an emoji.
    [GeneratedRegex(@"^(?<lead>(?>(?:<[^<>]*>|[0-9]{1,3}[.)](?= )|[^\p{L}\p{N}])*))(?<rest>.*)$")]
    private static partial Regex Parts();

    // `# systemctl status` is a command somebody pasted, not a title.
    [GeneratedRegex(@"^ {0,3}(?:# (?!\p{Ll})|#{2,3} |#{2,3}(?=[^ #]))")]
    private static partial Regex FormatLevel();

    [GeneratedRegex(@"#|\*\*|__|<h[1-6][^<>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingMark();

    // A quotation, a list item, a table cell or an indented block.
    [GeneratedRegex(@"^ {4}|[>|•]|(?:^| )[-+*](?= )")]
    private static partial Regex InsideAnother();

    [GeneratedRegex(@"</?[A-Za-z][^<>]*>")]
    private static partial Regex Tag();

    // `(withheld from everyone)` or `[inferred]`.
    [GeneratedRegex(@"^(?:\(.*\)|\[.*\])?$")]
    private static partial Regex Remark();

    [GeneratedRegex(@"^ +\p{L}")]
    private static partial Regex LongerName();

    [GeneratedRegex(@"^[ *_`]*[:\-–—]")]
    private static partial Regex Announcement();
}
