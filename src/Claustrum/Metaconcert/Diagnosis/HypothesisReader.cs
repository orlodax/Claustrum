using System.Globalization;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The entries of a diagnostician's ranking, cut at their `H<n>` lines and field labels and copied as they are: the director's one
// enumerated exception to passing pieces whole, since each field of the chosen entry goes to a different reader (NOTES.md "Metaconcert:
// the diagnosis path").
internal static partial class HypothesisReader
{
    /// <summary>The entries in the order of RANKING, or as listed where it does not say. Not numbered: that is the run's to do.</summary>
    public static Hypothesis[] Read(string member, string ranking)
    {
        Hypothesis[] listed = [.. Entries(ranking).Select(entry => Of(member, entry.Code, entry.Remark, entry.Said, entry.Lines))
            .Where(hypothesis => hypothesis.Statement.Length > 0)];
        string[] order = Order(Sections.Find(ranking, "RANKING") ?? "");
        return [.. listed
            .Select((hypothesis, at) => (hypothesis, at, place: Array.IndexOf(order, hypothesis.Code)))
            .OrderBy(entry => entry.place < 0 ? order.Length + entry.at : entry.place)
            .Select(entry => entry.hypothesis)];
    }

    /// <summary>The codes RANKING names that no entry read carries: a hypothesis its author ranked and the person would never see.</summary>
    public static string[] Unlisted(string ranking, Hypothesis[] read)
    {
        return [
            .. Code().Matches(Sections.Find(ranking, "RANKING") ?? "").Select(match => match.Value).Distinct(StringComparer.Ordinal)
                .Where(code => !read.Any(hypothesis => hypothesis.Code == code)),
        ];
    }

    /// <summary>A test on its own, as asked for in place of one that could not run.</summary>
    public static (string Test, string Outcome) ReadTest(string answer)
    {
        Dictionary<string, string> fields = Fields(answer.ReplaceLineEndings("\n").Split('\n')).Fields;
        return (fields.GetValueOrDefault("test") ?? "", fields.GetValueOrDefault("outcome map") ?? "");
    }

    // A remark beside the code (`H3 (forced, weak):`) is no part of the claim: it is shown to the person with how likely it is.
    private static Hypothesis Of(string member, string code, string remark, string said, List<string> lines)
    {
        (string before, Dictionary<string, string> fields) = Fields(lines);
        // Wrapped or continued, it is one statement up to the first field: cut to its first line it loses its conditions.
        string statement = Unemphasised(string.Join('\n', before.Split('\n').Prepend(said).Select(line => line.Trim()).Where(line => line.Length > 0)));
        return new Hypothesis(
            0, code, member, statement, Field("mechanism"), Field("predicts"), Field("test"), Field("outcome map"), Field("cost"),
            $"{Field("prior")} {remark}".Trim());

        string Field(string name) => fields.GetValueOrDefault(name) ?? "";
    }

    private static List<(string Code, string Remark, string Said, List<string> Lines)> Entries(string ranking)
    {
        string[] lines = ranking.ReplaceLineEndings("\n").Split('\n');
        int start = Array.FindIndex(lines, line => ListHeading().IsMatch(line));
        List<(string Code, string Remark, string Said, List<string> Lines)> entries = [];
        CodeFences fences = new();
        foreach (string line in lines.Skip(start + 1))
        {
            bool outside = fences.Outside(line);
            if (outside && EndHeading().IsMatch(line))
                break;

            if (outside && EntryLine().Match(line) is { Success: true } opened)
            {
                string code = $"H{int.Parse(opened.Groups["number"].Value, CultureInfo.InvariantCulture)}";
                // A second `H1:` is talk about the first.
                if (entries.All(entry => entry.Code != code))
                {
                    entries.Add((code, opened.Groups["remark"].Value, Unemphasised(opened.Groups["rest"].Value), []));
                    continue;
                }
            }

            if (entries.Count > 0)
                entries[^1].Lines.Add(line);
        }

        return entries;
    }

    private static (string Before, Dictionary<string, string> Fields) Fields(IEnumerable<string> lines)
    {
        Dictionary<string, List<string>> fields = new(StringComparer.Ordinal);
        List<string> before = [];
        List<string> current = before;
        CodeFences fences = new();
        foreach (string line in lines)
        {
            if (fences.Outside(line) && Label().Match(line) is { Success: true } label)
            {
                string name = label.Groups["label"].Value.ToLowerInvariant();
                if (fields.TryAdd(name, [label.Groups["rest"].Value]))
                {
                    current = fields[name];
                    continue;
                }
            }

            current.Add(line);
        }

        return (Trimmed(before), fields.ToDictionary(field => field.Key, field => Trimmed(field.Value), StringComparer.Ordinal));
    }

    // Blank lines and rules around a field are the list's, not the field's.
    private static string Trimmed(List<string> lines)
    {
        int first = 0;
        int last = lines.Count - 1;
        while (first <= last && Empty().IsMatch(lines[first]))
            first++;
        while (last >= first && Empty().IsMatch(lines[last]))
            last--;
        return string.Join('\n', lines.Skip(first).Take(last - first + 1)).TrimEnd();
    }

    // One code per line when the ranking is a list, or all of them as they come when it is a sentence.
    private static string[] Order(string ranking)
    {
        string[] leads = [.. ranking.Split('\n').Select(line => Lead().Match(line)).Where(match => match.Success).Select(match => match.Groups["code"].Value).Distinct(StringComparer.Ordinal)];
        return leads.Length >= 2 ? leads : [.. Code().Matches(ranking).Select(match => match.Value).Distinct(StringComparer.Ordinal)];
    }

    private static string Unemphasised(string text) => Emphasis().Replace(text.Trim(), "").Trim();

    [GeneratedRegex(@"^ {0,3}(?:#{1,4}[ \t]*|\*\*)[ \t]*HYPOTHES[EI]S\b", RegexOptions.IgnoreCase)]
    private static partial Regex ListHeading();

    [GeneratedRegex(@"^ {0,3}(?:#{1,4}[ \t]*|\*\*)[ \t]*(?:RANKING|WHAT WOULD CHANGE|CONTRACT CONFLICTS)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EndHeading();

    [GeneratedRegex(@"^ {0,3}(?:(?:[-+*]|[0-9]{1,2}[.)])[ \t]+)?(?:#{1,6}[ \t]*)?(?:\*\*|__)?[ \t]*H(?<number>[0-9]{1,2})[ \t]*(?:\*\*|__)?[ \t]*"
        + @"(?<remark>\([^()\n]*\)|\[[^\[\]\n]*\])?[ \t]*(?:\*\*|__)?[ \t]*(?:[:.)\-–—]|$)[ \t]*(?<rest>.*)$")]
    private static partial Regex EntryLine();

    [GeneratedRegex(@"^[ \t]*(?:[-+*][ \t]+)?(?:\*\*|__)?[ \t]*(?<label>Mechanism|Predicts|Test|Outcome map|Cost|Prior)[ \t]*(?:\*\*|__)?[ \t]*:(?:\*\*|__)?[ \t]*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Label();

    [GeneratedRegex(@"^[ \t]*(?:-{3,}|\*{3,})?[ \t]*$")]
    private static partial Regex Empty();

    [GeneratedRegex(@"^\s*(?:(?:[-+*]|[0-9]{1,2}[.)])\s+)?[*_` ]*(?<code>H[0-9]{1,2})\b")]
    private static partial Regex Lead();

    [GeneratedRegex(@"\bH[0-9]{1,2}\b")]
    private static partial Regex Code();

    [GeneratedRegex(@"^(?:\*\*|__)+|(?:\*\*|__)+$")]
    private static partial Regex Emphasis();
}
