using Claustrum.Core.Model;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Reasoning;

public sealed class ReasoningLedgerTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("claustrum-home-").FullName;

    public void Dispose() => TempTree.Delete(home);

    [Fact]
    public void ARowCountsAndQuotesNobody()
    {
        FindingSet findings = new([.. new[] { FindingGroup.Absent, FindingGroup.Absent, FindingGroup.Agent, FindingGroup.Covered, FindingGroup.Bends }
            .Select((group, index) => new GroupedFinding($"E{index}", new Finding($"E{index}", "mc-explorer", "A SECRET claim", "", IsCondition: false), group, ""))], []);
        MapWords words = MapWords.In("en", notMine: false);
        ReasoningMap map = new(MapPlan.Without("SECRET title", "SECRET", "SECRET", words, findings), findings, new ReasoningGaps(), words, "en", "Claude");
        ReasoningOutcome outcome = new(RunStatus.Success, null, map, ["mc-splitter", "mc-explorer"], Splits: 2);

        string row = ReasoningLedger.Row(outcome, map, isConversation: true, "/maps/2026-12-26-0905.html", new DateTime(2026, 12, 26, 9, 5, 0, DateTimeKind.Local));

        Assert.Equal("| 2026-12-26 | conversation | map 2026-12-26-0905 | splitter, explorer | 2 / 1 / 0 / 1 | 1 | 0 | clear after a second split | - | - | - | - | - |", row);
    }

    [Fact]
    public void TheHeaderIsWrittenOnceAndHasAColumnForEveryCell()
    {
        HomeRedirectPlatform platform = new(home);

        ReasoningLedger.Append(platform, "| one |");
        ReasoningLedger.Append(platform, "| two |");

        string[] lines = File.ReadAllLines(Path.Combine(home, ".metaconcert", "reasoning.md"));
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("| date | kind | subject |", lines[0], StringComparison.Ordinal);
        Assert.Equal(["| one |", "| two |"], lines[2..]);
        Assert.All(lines[..2], line => Assert.Equal(14, line.Count(letter => letter == '|')));
    }
}
