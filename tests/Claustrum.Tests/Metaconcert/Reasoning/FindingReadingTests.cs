using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert.Reasoning;

public sealed class FindingReadingTests
{
    private static readonly Dictionary<string, MemberFile> members = MemberLibrary.Embedded().Members;

    [Theory]
    [InlineData("**E1. A shop** - it stays open.", "A shop", "it stays open.")]
    [InlineData("- **E1. A shop** — it stays open.", "A shop", "it stays open.")]
    [InlineData("**E1.** **A shop** - it stays open.", "A shop", "it stays open.")]
    [InlineData("**E1**. A shop that is **always** open", "A shop that is **always** open", "")]
    [InlineData("#### E1. A shop\nIt stays open.", "A shop", "It stays open.")]
    [InlineData("E1) A shop\nIt stays open.", "A shop", "It stays open.")]
    [InlineData("**E1**: **A shop** - it stays open.", "A shop", "it stays open.")]
    [InlineData("**E1 - A shop** - it stays open.", "A shop", "it stays open.")]
    [InlineData("### E1 — A shop\nIt stays open.", "A shop", "It stays open.")]
    [InlineData("**E1.**\n**A shop**\nIt stays open.", "A shop", "It stays open.")]
    public void AFindingIsReadHoweverItIsSetOut(string written, string claim, string text)
    {
        ReaderFindings read = FindingReader.Read(members["mc-explorer"], $"### WAYS\n{written}\n### FIRST\nE1");

        Finding finding = Assert.Single(read.Findings);
        Assert.Equal((claim, text, "E1"), (finding.Claim, finding.Text, read.First));
    }

    [Fact]
    public void SectionsTheFormatKeepsForOtherThingsHoldNoFindings()
    {
        ReaderFindings read = FindingReader.Read(members["mc-bias-reader"], "### MARKS\n**B1. A leap** (habit)\n> \"so it works\" [U2]\n\nMissing: a case.\n### FIRST\nB1. It decides all.\n### DROPPED\n**B2. A hint** - as good as mine.");

        Finding finding = Assert.Single(read.Findings);
        Assert.Equal("(habit)\n> \"so it works\" [U2]\n\nMissing: a case.", finding.Text);
    }

    // The headings stay in English by the contract, and a model can translate them all the same.
    [Fact]
    public void AFindingUnderATranslatedHeadingIsNotLost()
    {
        ReaderFindings read = FindingReader.Read(members["mc-explorer"], "### MODI\n**E1. Un negozio** - resta aperto.\n### FATTORI\n**E2. Le chiavi** - le ha la scuola.\n### FIRST: E2");

        Assert.Equal(["E1", "E2"], read.Findings.Select(finding => finding.Id));
        Assert.Equal("E2", read.First);
    }

    // Three answers with no finding in them: nothing was found, something was and could not be read, and nobody did the work.
    [Theory]
    [InlineData("### MARKS\nNo marks. I tested three steps.\n### FIRST\nnone\n### DROPPED\nB1. A hint.", true, false)]
    [InlineData("### MARKS\nThe first is a leap.\n### FIRST\nB1", true, true)]
    [InlineData("### MARKS\nB1 | a leap\n### FIRST\nnone", true, true)]
    [InlineData("I could not open the file, so I stop here.", false, false)]
    [InlineData("", false, false)]
    public void NothingFoundIsNotTheSameAsNothingRead(string answer, bool answered, bool garbled)
    {
        ReaderFindings read = FindingReader.Read(members["mc-bias-reader"], answer);

        Assert.Empty(read.Findings);
        Assert.Equal((answered, garbled), (read.Answered, read.Garbled));
    }

    [Theory]
    [InlineData("**E1. A shop** - open.\n**E2 | A van** - it goes round.", "E1")]
    [InlineData("**E1. A shop** - open.\n**E2.**", "E1")]
    [InlineData("**E1. A shop** - open.", "E3")]
    public void OneFindingThatCannotBeReadIsNoticedAmongOthers(string ways, string first)
    {
        ReaderFindings read = FindingReader.Read(members["mc-explorer"], $"### WAYS\n{ways}\n### FIRST\n{first}");

        Assert.Equal("E1", Assert.Single(read.Findings).Id);
        Assert.True(read.Garbled);
    }

    // What the reader set aside is not a finding, whatever it called the place.
    [Fact]
    public void ATranslatedHeadingAfterTheFirstHoldsNoFindings()
    {
        ReaderFindings read = FindingReader.Read(members["mc-bias-reader"], "### MARKS\n**B1. A leap** (habit)\n### FIRST\nB1\n### SCARTATI\n**B2. A hint** - too little.");

        Assert.Equal("B1", Assert.Single(read.Findings).Id);
        Assert.False(read.Garbled);
    }

    [Theory]
    [InlineData("LEAK\n\n### WAYS\n**E1. A shop** - open.", true)]
    [InlineData("### WAYS\n**E1. A LEAK in the roof** - open.", false)]
    public void TheAlarmIsTheFirstWord(string answer, bool leak) => Assert.Equal(leak, FindingReader.Read(members["mc-explorer"], answer).SaysLeak);

    [Fact]
    public void OnlyWhatTheIdeaNeedsIsACondition()
    {
        ReaderFindings read = FindingReader.Read(members["mc-critic"], "### MUST BE TRUE\n**C1. Parents stay** - [bet]\n### BREAKS WHERE\n**C2. Nobody borrows** - so what.");

        Assert.Equal([true, false], read.Findings.Select(finding => finding.IsCondition));
    }

    [Theory]
    [InlineData("#### E1 touched human", "touched", false)]
    [InlineData("#### **E1** — touched, agent", "touched", true)]
    [InlineData("### E1: Covered (human)", "covered", false)]
    [InlineData("**E1 absent**", "absent", false)]
    [InlineData("#### E1 covered (agent)", "covered", true)]
    [InlineData("#### E1 (covered by the agent)", "covered", true)]
    [InlineData("- E1: touched, agent", "touched", true)]
    [InlineData("| E1 | absent | - |", "absent", false)]
    public void ALabelIsReadHoweverItsHeadingIsSetOut(string heading, string label, bool byAgent)
    {
        Dictionary<string, Coverage> coverage = CoverageReader.Read($"### COVERAGE\n{heading}\n> \"a quote\" [U3]\n\nLeft: the rest\n#### C1 absent\nSearched: x");

        Assert.Equal(new Coverage(label, byAgent, "> \"a quote\" [U3]\n\nLeft: the rest"), coverage["E1"]);
        Assert.Equal(2, coverage.Count);
    }

    // "Already dealt with" is the one place the person will not look again.
    [Theory]
    [InlineData("covered human", "absent")]
    [InlineData("absent", "covered human")]
    public void AFindingLabelledTwiceKeepsTheLabelThatShowsIt(string first, string second) =>
        Assert.Equal("absent", CoverageReader.Read($"#### E1 {first}\nx\n#### E1 {second}\ny")["E1"].Label);

    [Theory]
    [InlineData("absent", false, "Absent")]
    [InlineData("touched", false, "Touched")]
    [InlineData("touched", true, "Agent")]
    [InlineData("covered", false, "Covered")]
    [InlineData("covered", true, "Agent")]
    [InlineData(null, false, "Other")]
    public void OnlyThePersonsOwnWordsCoverAPoint(string? label, bool byAgent, string group)
    {
        ReaderFindings read = new([new Finding("E1", "mc-explorer", "A shop", "", IsCondition: false)], "E1", Answered: true, Garbled: false);

        FindingSet set = FindingSet.Of([(members["mc-explorer"], read)], label is null ? [] : new() { ["E1"] = new Coverage(label, byAgent, "") });

        Assert.Equal(group, Assert.Single(set.All).Group.ToString());
        Assert.Equal(group == "Covered" ? 0 : 1, set.First.Length);
    }

    // A member somebody adds can use a letter that is taken.
    [Fact]
    public void TwoReadersWithTheSameLetterKeepBothFindings()
    {
        MemberFile added = members["mc-explorer"] with { Name = "mc-zoologist", Produces = ["zoology"] };
        ReaderFindings read = new([new Finding("E1", "x", "A claim", "", IsCondition: false)], "E1", Answered: true, Garbled: false);

        FindingSet set = FindingSet.Of([(added, read), (members["mc-explorer"], read)], new() { ["E1"] = new Coverage("absent", ByAgent: false, "") });

        Assert.Equal([("E1", FindingGroup.Absent), ("E1-2", FindingGroup.Other)], set.All.Select(item => (item.Id, item.Group)));
        Assert.Equal(["E1", "E1-2"], set.First);
    }
}
