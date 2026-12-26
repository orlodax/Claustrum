using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert;

public sealed class MemberFileParserTests
{
    [Fact]
    public void EveryBuiltInMemberHasAContractThatCanBeKept()
    {
        MemberLibrary library = MemberLibrary.Embedded();

        Assert.Equal(
        [
            "mc-adversary", "mc-bias-reader", "mc-builder", "mc-cartographer", "mc-comparer", "mc-critic", "mc-diagnostician", "mc-explorer",
            "mc-falsify", "mc-groundwork", "mc-historian", "mc-mapper", "mc-observer", "mc-oracle", "mc-ordinary-day", "mc-precedent", "mc-premortem", "mc-signature", "mc-splitter", "mc-verifier",
        ], library.Members.Keys.Order(StringComparer.Ordinal));
        Assert.Matches("^metaconcert [0-9a-f]{40}$", library.Origin);
        Assert.All(library.Members.Values, member => Assert.Contains("## MEMBRANE", member.SystemPrompt, StringComparison.Ordinal));
    }

    [Fact]
    public void AValueGoesOnOverIndentedLinesAndItsRemarksAreNotNames()
    {
        Dictionary<string, MemberFile> members = MemberLibrary.Embedded().Members;

        Assert.Equal(["quarantine", "chosen-hypothesis", "hypothesis-ranking", "deliberation", "rationale", "which-outcome-the-human-hopes-for"], members["mc-falsify"].Never);
        Assert.Equal(["quarantine"], members["mc-observer"].Never);
    }

    [Fact]
    public void TheObserversSectionsBecomeTheBriefAndTheQuarantine()
    {
        MemberFile observer = MemberLibrary.Embedded().Members["mc-observer"];

        Assert.Equal(["OBSERVED", "REPRODUCTION", "ENVIRONMENT", "CONSTRAINTS", "MISSING"], observer.Sections["symptom-brief"]);
        Assert.Equal(["QUARANTINED"], observer.Sections["quarantine"]);
    }

    [Fact]
    public void HowHardAMemberThinksIsItsOwnToSay()
    {
        string silent = TestMembers.Text();
        string deep = silent.Replace("model: sonnet\n---", "model: sonnet\neffort: xhigh\n---", StringComparison.Ordinal);
        string unknown = deep.Replace("xhigh", "enormous", StringComparison.Ordinal);

        Assert.Empty(MemberFileParser.Parse(silent, "x").Effort);
        Assert.Equal("xhigh", MemberFileParser.Parse(deep, "x").Effort);
        Assert.Contains("effort 'enormous' is none of", Assert.Throws<MetaconcertException>(() => MemberFileParser.Parse(unknown, "x")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWithWindowsLineEndingsReadsTheSame() =>
        Assert.Equal(["problem", "constraints"], MemberFileParser.Parse(TestMembers.Text(receives: "problem, constraints").ReplaceLineEndings("\r\n"), "x").Receives);

    [Theory]
    [InlineData("problem, quarantine", "idea", "Read", "asks for quarantine, which goes to no member")]
    [InlineData("problem, human-estimate", "idea", "Read", "asks for human-estimate, which goes to no member")]
    [InlineData("problem, idea", "idea", "Read", "idea is both received and never received")]
    [InlineData("problem", "idea", "Read, Agent, Skill", "Agent, Skill cannot be given to a sealed member")]
    public void ABrokenContractIsRefused(string receives, string never, string tools, string reason)
    {
        MetaconcertException refusal = Assert.Throws<MetaconcertException>(() => TestMembers.Parse(receives: receives, never: never, tools: tools));

        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("other = FINDINGS", "does not name a piece it produces")]
    [InlineData("findings = CONCLUSION", "names CONCLUSION, which its output format does not have")]
    public void ASectionsLineMustMatchTheFile(string sections, string reason) =>
        Assert.Contains(reason, Assert.Throws<MetaconcertException>(() => TestMembers.Parse(sections: sections)).Message, StringComparison.Ordinal);

    // Each name becomes a file, a folder or a mark in a message.
    [Theory]
    [InlineData("name: mc-test", "name: a/../../../outside", "'a/../../../outside' cannot be a name")]
    [InlineData("produces:  findings", "produces:  Findings", "'Findings' cannot be a name")]
    [InlineData("receives:  problem", "receives:  problem, ../idea", "'../idea' cannot be a name")]
    [InlineData("never:     idea", "never:     idea\n    never:     reasons", "'never' is written twice")]
    public void AFileWhoseNamesCannotBeUsedIsRefused(string stated, string instead, string reason) =>
        Assert.Contains(
            reason,
            Assert.Throws<MetaconcertException>(() => MemberFileParser.Parse(TestMembers.Text().Replace(stated, instead, StringComparison.Ordinal), "x")).Message,
            StringComparison.Ordinal);

    [Fact]
    public void AFileWithNoMembraneIsRefused() =>
        Assert.Contains(
            "no '## MEMBRANE' block",
            Assert.Throws<MetaconcertException>(() => MemberFileParser.Parse("---\nname: mc-x\ntools: Read\nmodel: opus\n---\n\nHello.\n", "mc-x.md")).Message,
            StringComparison.Ordinal);
}
