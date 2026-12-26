using System.Text;

namespace Claustrum.Metaconcert;

// The written report. Its first line is the one Metaconcert's own conversation.py looks for to leave reports out of a later run.
internal static class MapReport
{
    private static readonly FindingGroup[] headings =
        [FindingGroup.Absent, FindingGroup.Agent, FindingGroup.Touched, FindingGroup.Bends, FindingGroup.Facts, FindingGroup.Other];

    public static string Write(ReasoningMap map)
    {
        MapWords words = map.Words;
        StringBuilder text = new();
        Paragraph($"## Metaconcert · {map.Plan.Title}");
        Paragraph($"**{words.Problem}:** {map.Plan.Steps[0].Text}");
        Paragraph($"**{words.Idea}:** {map.Plan.Idea}");
        foreach (string note in map.Notes())
            Paragraph(note);
        if (map.Findings.First.Length > 0)
            Paragraph($"**{words.Start}:** {string.Join("; ", map.Findings.First.Select(NameOf))}");

        foreach (FindingGroup group in headings)
        {
            GroupedFinding[] members = [.. map.Findings.All.Where(item => item.Group == group)];
            string[] notes = map.NotesUnder(group);
            if (members.Length == 0 && (group is FindingGroup.Agent or FindingGroup.Other || !map.MayBeEmpty(group)))
                continue;

            text.Append($"### {TitleOf(map, group)}\n");
            foreach (GroupedFinding item in members)
                text.Append($"- **{Sentence(NameOf(item.Id))}** {map.ClaimOf(item)}\n");
            foreach (string note in members.Length == 0 && notes.Length == 0 ? [words.None] : notes)
                text.Append(note).Append('\n');
            text.Append('\n');
        }

        foreach (string[] pair in map.Plan.Same)
        {
            Paragraph(words.Same
                .Replace("{a}", $"«{NameOf(pair[0])}»", StringComparison.Ordinal)
                .Replace("{b}", $"«{NameOf(pair[1])}»", StringComparison.Ordinal));
        }

        string[] covered = [.. map.Findings.All.Where(item => item.Group == FindingGroup.Covered).Select(item => NameOf(item.Id))];
        if (covered.Length > 0)
            Paragraph($"**{words.Covered}:** {string.Join("; ", covered)}");
        text.Append(words.Close);
        return text.ToString();

        string NameOf(string id) => map.Plan.Places[id].Name;

        void Paragraph(string line) => text.Append(line).Append("\n\n");
    }

    public static string TitleOf(ReasoningMap map, FindingGroup group) => group switch
    {
        FindingGroup.Absent => map.Words.Absent,
        FindingGroup.Agent => map.Words.Agent.Replace("{agent}", map.AgentName, StringComparison.Ordinal),
        FindingGroup.Touched => map.Words.Touched,
        FindingGroup.Bends => map.Words.Bends,
        FindingGroup.Facts => map.Words.Facts,
        FindingGroup.Covered => map.Words.Covered,
        _ => map.Words.Other,
    };

    private static string Sentence(string name) => name[^1] is '?' or '!' or '.' ? name : $"{name}.";
}
