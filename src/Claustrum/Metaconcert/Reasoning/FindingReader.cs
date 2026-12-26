using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Reads the findings out of a reader's answer, for the person. Where the cutter gives a doubtful passage to nobody, this keeps it: nothing
// is withheld here, and a finding lost in silence would read as "nothing found".
internal static partial class FindingReader
{
    private const string FirstSection = "FIRST";
    private const string ConditionSection = "MUST BE TRUE";
    private const string HoldsSection = "HOLDS";
    private const string NotCheckedSection = "NOT CHECKED";

    // Text above every heading, or under one nobody declared; and the same once FIRST has passed.
    private const string Unnamed = "";
    private const string SetAside = "-";

    public static ReaderFindings Read(MemberFile reader, string answer)
    {
        (string[] holding, string letters) = FormatOf(reader);
        Dictionary<string, StringBuilder> said = new(StringComparer.Ordinal);
        List<Finding> findings = [];
        StringBuilder text = new();
        string section = Unnamed;
        Finding? open = null;

        foreach (string line in answer.ReplaceLineEndings("\n").Split('\n'))
        {
            Match start = Start().Match(line);
            if (start.Success && MayHoldFindings(section))
            {
                Close();
                (string claim, string after) = ClaimIn(start);
                open = new Finding(start.Groups["id"].Value, reader.Name, claim, "", section == ConditionSection);
                text.Append(after).Append('\n');
            }
            else if (!start.Success && SectionLine.Read(reader.Headings, line) is { } heading && (heading.AtFormatLevel || heading.Sure))
            {
                Close();
                section = reader.Headings.Contains(heading.Name) ? heading.Name : said.ContainsKey(FirstSection) ? SetAside : Unnamed;
                SaidIn(section).Append(heading.Opening).Append('\n');
            }
            else if (open is not null)
                text.Append(line).Append('\n');
            else
                SaidIn(section).Append(line).Append('\n');
        }

        Close();
        string[] named = [.. Id().Matches(Said(FirstSection)).Select(match => match.Value)];
        string[] started = [.. holding.Append(Unnamed).Select(Said).Concat(findings.Select(finding => finding.Text))
            .SelectMany(part => LooseStart().Matches(part)).Select(match => match.Groups["id"].Value).Where(id => letters.Contains(id[0]))];
        bool answered = findings.Count > 0 || (holding.Length == 0 ? !string.IsNullOrWhiteSpace(answer) : holding.Any(said.ContainsKey));
        return new ReaderFindings(
            [.. findings], named.FirstOrDefault(IsRead), answered, Garbled: named.Concat(started).Any(id => !IsRead(id)))
        {
            SaysLeak = LeakAlarm().IsMatch(answer),
            Holds = Said(HoldsSection),
            NotChecked = Said(NotCheckedSection),
        };

        bool IsRead(string id) => findings.Exists(finding => finding.Id == id);

        string Said(string name) => said.GetValueOrDefault(name)?.ToString().Trim() ?? "";

        StringBuilder SaidIn(string name) => said.TryGetValue(name, out StringBuilder? found) ? found : said[name] = new StringBuilder();

        void Close()
        {
            // A claim alone on the line after its number is still the claim.
            if (open is not null && open.Claim.Length == 0)
            {
                string[] rest = text.ToString().Trim().Split('\n', 2);
                open = open with { Claim = rest[0].Trim(' ', '*') };
                text.Clear().Append(rest.Length > 1 ? rest[1] : "");
            }

            if (open is { Claim.Length: > 0 })
                findings.Add(open with { Text = Dash().Replace(text.ToString().Trim(), "") });
            else if (open is not null)
                SaidIn(Unnamed).Append(open.Id).Append('\n');
            open = null;
            text.Clear();
        }

        // DROPPED and HOLDS list ids too. A heading nobody declared may be one of the format's, translated: before FIRST it holds findings,
        // after it what the reader set aside.
        bool MayHoldFindings(string name) => name switch
        {
            Unnamed => !said.ContainsKey(FirstSection),
            FirstSection or SetAside => false,
            _ => holding.Length == 0 || holding.Contains(name),
        };
    }

    // The sections in which the member's own output format shows a finding, and the letters it numbers them with.
    private static (string[] Holding, string Letters) FormatOf(MemberFile reader)
    {
        List<string> holding = [];
        string letters = "";
        string section = "";
        foreach (string line in reader.SystemPrompt.Split('\n'))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
                section = SectionName.Normalise(line);
            else if (section.Length > 0 && Start().Match(line) is { Success: true } start)
            {
                letters += start.Groups["id"].Value[0];
                if (!holding.Contains(section))
                    holding.Add(section);
            }
        }

        return ([.. holding], letters);
    }

    // `**E1. The claim** - why`, `**E1.** **The claim** - why`, `**E1**: **The claim** - why`, and a claim nobody set in bold: then it is the whole line.
    private static (string Claim, string After) ClaimIn(Match start)
    {
        string said = start.Groups["rest"].Value.Trim();
        bool bold = start.Groups["bold"].Success && !start.Groups["closed"].Success;
        if (bold && said.StartsWith("**", StringComparison.Ordinal))
        {
            bold = false;
            said = said[2..].TrimStart();
        }

        if (!bold && said.StartsWith("**", StringComparison.Ordinal))
        {
            bold = true;
            said = said[2..];
        }

        int end = bold ? said.IndexOf("**", StringComparison.Ordinal) : -1;
        return end > 0 ? (said[..end].Trim(), said[(end + 2)..].Trim()) : (said.Trim(' ', '*'), "");
    }

    // A dash after the number only where the line is set out as a title: `E1 - ...` in a sentence is a mention.
    [GeneratedRegex(@"^ {0,3}(?:[-*+] +)?(?:(?:#{1,6} +)?(?<bold>\*\*)?(?<id>[A-Z][0-9]{1,2})(?<closed>\*\*)?[.:)](?!\d)|(?:#{1,6} +(?<bold>\*\*)?|(?<bold>\*\*))(?<id>[A-Z][0-9]{1,2})(?<closed>\*\*)? *[-–—])(?<rest>.*)$")]
    private static partial Regex Start();

    // Something numbered begins here, whatever comes after the number.
    [GeneratedRegex(@"^\W*(?<id>[A-Z][0-9]{1,2})\b", RegexOptions.Multiline)]
    private static partial Regex LooseStart();

    [GeneratedRegex(@"\b[A-Z][0-9]{1,2}\b")]
    private static partial Regex Id();

    [GeneratedRegex(@"^[-–—] *")]
    private static partial Regex Dash();

    [GeneratedRegex(@"^\W*LEAK\b")]
    private static partial Regex LeakAlarm();
}
