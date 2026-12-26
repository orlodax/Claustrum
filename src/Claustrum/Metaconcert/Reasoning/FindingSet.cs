using System.Text;

namespace Claustrum.Metaconcert;

/// <summary>Everything the readers of one run found, sorted by what the comparer established. <see cref="First"/>: where the person is told to start.</summary>
internal sealed record FindingSet(GroupedFinding[] All, string[] First)
{
    // What a reader looked for decides its heading; the comparer decides only for the ones that never saw the source.
    private static readonly string[] order = ["exploration", "premortem", "ordinary-days", "groundwork", "precedents", "critique", "bias-marks", "verification"];

    public static FindingSet Of(IEnumerable<(MemberFile Reader, ReaderFindings Read)> readers, Dictionary<string, Coverage> coverage)
    {
        List<GroupedFinding> all = [];
        List<string> first = [];
        foreach ((MemberFile reader, ReaderFindings read) in readers.OrderBy(item => PlaceOf(item.Reader)).ThenBy(item => item.Reader.Name, StringComparer.Ordinal))
        {
            foreach (Finding finding in read.Findings)
            {
                // Two readers can use the same letter; the comparer's label belongs to the one that used it first.
                string id = finding.Id;
                for (int next = 2; all.Exists(item => item.Id == id); next++)
                    id = $"{finding.Id}-{next}";
                Coverage? found = id == finding.Id ? coverage.GetValueOrDefault(id) : null;
                all.Add(new GroupedFinding(id, finding, GroupOf(reader, found), found?.Proof ?? ""));
                if (finding.Id == read.First && all[^1].Group != FindingGroup.Covered)
                    first.Add(id);
            }
        }

        return new FindingSet([.. all], [.. first]);
    }

    /// <summary>The findings as the mapper gets them: the reader's words, and the comparer's quotes under them.</summary>
    public string Collected()
    {
        StringBuilder text = new("### FINDINGS\n");
        foreach (GroupedFinding item in All)
        {
            string reader = item.Finding.Reader.StartsWith("mc-", StringComparison.Ordinal) ? item.Finding.Reader[3..] : item.Finding.Reader;
            string condition = item.Finding.IsCondition ? ", condition" : "";
            text.Append($"\n**{item.Id}. {item.Finding.Claim}** (reader: {reader}{condition})\n");
            foreach (string part in new[] { item.Finding.Text, item.Proof }.Where(part => part.Length > 0))
                text.Append(part).Append('\n');
        }

        return text.ToString();
    }

    private static FindingGroup GroupOf(MemberFile reader, Coverage? coverage)
    {
        if (reader.Produces.Contains("bias-marks"))
            return FindingGroup.Bends;
        if (reader.Produces.Contains("verification"))
            return FindingGroup.Facts;

        return coverage switch
        {
            // Only the person's own words cover a point, whatever the label says.
            { Label: not "absent", ByAgent: true } => FindingGroup.Agent,
            { Label: "absent" } => FindingGroup.Absent,
            { Label: "touched" } => FindingGroup.Touched,
            { Label: "covered" } => FindingGroup.Covered,
            _ => FindingGroup.Other,
        };
    }

    private static int PlaceOf(MemberFile reader)
    {
        int place = Array.FindIndex(order, reader.Produces.Contains);
        return place < 0 ? order.Length : place;
    }
}
