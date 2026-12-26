using System.Globalization;
using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

// One row per run in ~/.metaconcert/reasoning.md, the file Metaconcert's skill writes too. It outlives the maps, so it quotes nobody and names no
// subject: the map's own file name says which run it was. The last columns are the person's to fill.
internal static class ReasoningLedger
{
    private const string Header = """
        | date | kind | subject | members run | absent / agent only / touched / covered | marks | not matching | leak | not seen | known | beside | changed something | later |
        |---|---|---|---|---|---|---|---|---|---|---|---|---|

        """;

    public static string Row(ReasoningOutcome outcome, ReasoningMap map, bool isConversation, string mapPath, DateTime now)
    {
        string members = string.Join(", ", outcome.Answered.Select(name => name.StartsWith("mc-", StringComparison.Ordinal) ? name[3..] : name));
        string again = outcome.Splits > 1 ? " after a second split" : "";
        string leak = $"{(map.Gaps.Leaked ? "still there" : map.Gaps.LeakUnstated ? "not stated" : "clear")}{again}";
        return $"| {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} | {(isConversation ? "conversation" : "text")} | map {Path.GetFileNameWithoutExtension(mapPath)} | {members} "
            + $"| {Count(FindingGroup.Absent)} / {Count(FindingGroup.Agent)} / {Count(FindingGroup.Touched)} / {Count(FindingGroup.Covered)} "
            + $"| {Count(FindingGroup.Bends)} | {Count(FindingGroup.Facts)} | {leak} | - | - | - | - | - |";

        int Count(FindingGroup group) => map.Findings.All.Count(item => item.Group == group);
    }

    public static void Append(IPlatform platform, string row)
    {
        string folder = Path.Combine(platform.HomeDirectory, ".metaconcert");
        RunFolder.CreateOwnerOnly(folder);
        string path = Path.Combine(folder, "reasoning.md");
        File.AppendAllText(path, File.Exists(path) ? $"{row}\n" : $"{Header.ReplaceLineEndings("\n")}{row}\n");
    }
}
