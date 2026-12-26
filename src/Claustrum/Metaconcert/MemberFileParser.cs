using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// Reads a member file and refuses one whose contract cannot be kept, before anything runs. The keys are the ones metaconcert's
// MEMBER-TEMPLATE.md documents; a value may go on over indented lines and carry a comment in parentheses.
internal static partial class MemberFileParser
{
    // What a sealed start was measured with (NOTES.md "A sealed start"). A tool that starts agents, loads skills or reaches a server is not here.
    private static readonly string[] sealableTools = ["Read", "Grep", "Glob", "Edit", "Write", "Bash", "WebSearch", "WebFetch"];

    private static readonly string[] efforts = ["low", "medium", "high", "xhigh", "max"];

    public static MemberFile Parse(string text, string origin)
    {
        string normalised = text.ReplaceLineEndings("\n");
        Match file = Frontmatter().Match(normalised);
        if (!file.Success)
            throw new MetaconcertException($"{origin}: no frontmatter");

        Dictionary<string, string> header = Fields(file.Groups["header"].Value, origin);
        string body = file.Groups["body"].Value.Trim('\n') + "\n";
        Match membrane = Membrane().Match(body);
        if (!membrane.Success)
            throw new MetaconcertException($"{origin}: no '## MEMBRANE' block, so nothing says what it may receive");

        Dictionary<string, string> contract = Fields(membrane.Groups["block"].Value, origin);
        string[] produces = Names(Required(contract, "produces", origin));
        string[] headings = [.. Heading().Matches(body).Select(match => SectionName.Normalise(match.Groups["name"].Value)).Distinct(StringComparer.Ordinal)];
        MemberFile member = new(
            Name: Required(header, "name", origin),
            SystemPrompt: body,
            Model: Required(header, "model", origin),
            Tools: List(Required(header, "tools", origin)),
            Phase: Required(contract, "phase", origin),
            Domain: Required(contract, "domain", origin),
            Receives: Names(Required(contract, "receives", origin)),
            Never: Names(Required(contract, "never", origin)),
            Produces: produces,
            Headings: headings,
            Sections: SectionsOf(contract.GetValueOrDefault("sections"), produces, headings, origin))
        {
            Effort = header.GetValueOrDefault("effort") ?? "",
        };

        RefuseBrokenContract(member, origin);
        return member;
    }

    private static void RefuseBrokenContract(MemberFile member, string origin)
    {
        if (member.Produces.Length == 0)
            throw new MetaconcertException($"{origin}: 'produces' names nothing");

        if (member.Effort.Length > 0 && !efforts.Contains(member.Effort, StringComparer.Ordinal))
            throw new MetaconcertException($"{origin}: effort '{member.Effort}' is none of {string.Join(", ", efforts)}");

        // Each of these becomes a path or a mark in a message.
        string[] unusable = [.. new[] { member.Name }.Concat(member.Receives).Concat(member.Never).Concat(member.Produces).Where(name => !PieceName.IsValid(name))];
        if (unusable.Length > 0)
            throw new MetaconcertException($"{origin}: '{string.Join("', '", unusable)}' cannot be a name (lower-case letters, digits and hyphens)");

        string[] held = [.. member.Receives.Where(HeldPieces.Contains)];
        if (held.Length > 0)
            throw new MetaconcertException($"{origin}: asks for {string.Join(", ", held)}, which goes to no member");

        string[] both = [.. member.Receives.Intersect(member.Never, StringComparer.Ordinal)];
        if (both.Length > 0)
            throw new MetaconcertException($"{origin}: {string.Join(", ", both)} is both received and never received");

        string[] unsealable = [.. member.Tools.Except(sealableTools, StringComparer.Ordinal)];
        if (unsealable.Length > 0)
            throw new MetaconcertException($"{origin}: {string.Join(", ", unsealable)} cannot be given to a sealed member (it may have: {string.Join(", ", sealableTools)})");
    }

    // `sections: brief = OBSERVED, MISSING; quarantine = QUARANTINED`. Without it a piece is the section of its own name, if there is one: the
    // builder's `diff` has none, since it is read from the branch and not from what the builder says.
    private static Dictionary<string, string[]> SectionsOf(string? declared, string[] produces, string[] headings, string origin)
    {
        if (declared is null && produces.Length == 1)
            return [];

        Dictionary<string, string[]> sections = produces.ToDictionary(name => name, name => (string[])[SectionName.Normalise(name)], StringComparer.Ordinal);
        foreach (string entry in (declared ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] sides = entry.Split('=', 2, StringSplitOptions.TrimEntries);
            if (sides.Length != 2 || !sections.ContainsKey(sides[0]))
                throw new MetaconcertException($"{origin}: 'sections' entry '{entry}' does not name a piece it produces");

            string[] names = [.. List(sides[1]).Select(SectionName.Normalise)];
            string[] undeclared = [.. names.Except(headings, StringComparer.Ordinal)];
            if (undeclared.Length > 0)
                throw new MetaconcertException($"{origin}: 'sections' names {string.Join(", ", undeclared)}, which its output format does not have");
            sections[sides[0]] = names;
        }

        string[] shared = [.. sections.Values.SelectMany(names => names).GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key)];
        return shared.Length == 0 ? sections : throw new MetaconcertException($"{origin}: section {string.Join(", ", shared)} belongs to more than one piece");
    }

    private static Dictionary<string, string> Fields(string block, string origin)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        string? key = null;
        foreach (string line in block.Split('\n'))
        {
            if (Field().Match(line) is { Success: true } field)
            {
                key = field.Groups["key"].Value;
                if (!fields.TryAdd(key, field.Groups["value"].Value.Trim()))
                    throw new MetaconcertException($"{origin}: '{key}' is written twice");
            }
            else if (key is not null && line.Trim() is { Length: > 0 } more)
                fields[key] = $"{fields[key]} {more}";
        }

        return fields;
    }

    private static string Required(Dictionary<string, string> fields, string key, string origin) =>
        fields.GetValueOrDefault(key) is { Length: > 0 } value ? value : throw new MetaconcertException($"{origin}: '{key}' is missing");

    // Artifact names: a trailing remark in parentheses is a note to the reader, not a name.
    private static string[] Names(string value) => [.. List(Remark().Replace(value, "")).Distinct(StringComparer.Ordinal)];

    private static string[] List(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"\A---\n(?<header>.*?)\n---\n(?<body>.*)\z", RegexOptions.Singleline)]
    private static partial Regex Frontmatter();

    // The block is the indented lines right under the heading; the first line back at the margin ends it.
    [GeneratedRegex(@"^## MEMBRANE[ \t]*\n(?<block>(?:[ \t]*\n|[ \t]+\S.*\n)+)", RegexOptions.Multiline)]
    private static partial Regex Membrane();

    [GeneratedRegex(@"^\s{0,4}(?<key>[a-z]+):(?:\s+(?<value>.*))?$")]
    private static partial Regex Field();

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex Remark();

    [GeneratedRegex(@"^### +(?<name>.+?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Heading();
}
