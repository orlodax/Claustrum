using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// Who is in a run: the built-in members, the repository's own, and what either may ask for.
public sealed class DiagnosisRosterTests : IDisposable
{
    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    [Fact]
    public void TheBuiltInMembersStaffEveryPartOfThePath()
    {
        DiagnosisRoster roster = DiagnosisRoster.Load(run.Platform, MemberLibrary.Embedded(), run.Repo);

        Assert.Empty(roster.NotUsed);
        Assert.Empty(roster.Missing());
        Assert.Equal(9, roster.Members.Length);
    }

    [Theory]
    [InlineData("build", "quarantine", "findings", "Read", "asks for quarantine, which goes to no member")]
    [InlineData("build", "hunch", "findings", "Read", "asks for hunch, which goes to no member")]
    [InlineData("attack", "human-estimate", "findings", "Read", "asks for human-estimate, which goes to no member")]
    [InlineData("attack", "model-delta", "findings", "Read", "asks for model-delta, which goes to no member")]
    [InlineData("attack", "raw-report", "findings", "Read", "it receives raw-report, which holds what is suspected")]
    [InlineData("intake", "raw-report", "notes", "Read", "it receives raw-report, so it may write the symptom brief and the quarantine")]
    [InlineData("attack", "hypothesis-ranking", "findings", "Read", "it receives hypothesis-ranking")]
    [InlineData("map", "symptom-brief", "quarantine", "Read", "it produces quarantine, which is written in intake only")]
    [InlineData("attack", "diff", "model-delta", "Read", "it produces model-delta, which is written in build only")]
    [InlineData("map", "symptom-brief", "decision", "Read", "it produces decision, which Claustrum writes itself")]
    [InlineData("falsify", "symptom-brief", "observation", "Read", "a member that runs the test receives the test and its outcomes only")]
    [InlineData("attack", "diff, gossip", "findings", "Read", "it receives gossip, which no member writes")]
    [InlineData("ledger", "diff", "findings", "Read", "the ledger is written by Claustrum")]
    [InlineData("review", "diff", "findings", "Read", "'review' is no phase of this path")]
    [InlineData("attack", "diff", "findings", "Read, Task", "Task cannot be given to a sealed member")]
    public void ARepositorysMemberThatAsksForWhatItMayNotHaveIsNotUsed(string phase, string receives, string produces, string tools, string why)
    {
        Member("mc-extra", phase, receives, produces, tools);

        DiagnosisRoster roster = DiagnosisRoster.Load(run.Platform, MemberLibrary.Embedded(), run.Repo);

        Assert.Null(roster.Find("mc-extra"));
        Assert.Contains(why, Assert.Single(roster.NotUsed), StringComparison.Ordinal);
    }

    // Started with an empty message it would answer about nothing, at the person's cost.
    [Theory]
    [InlineData("map", "map-check")]
    [InlineData("attack", "referenced-files")]
    public async Task ARepositorysMemberWithNothingToReceiveIsNotStartedAndTheRunSaysSoAsync(string phase, string receives)
    {
        Member("mc-idle", phase, receives, "notes");
        run.Crew.Answers["mc-idle"] = ["### FINDINGS\nnothing was sent"];

        await run.ToTheQuestionsAsync();
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("is done", done.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-idle"));
        Assert.Contains(run.State().Defects, defect => defect.Contains("mc-idle", StringComparison.Ordinal));
        Assert.Contains("mc-idle", await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedMemberIsNamedAtTheStartAndNeverRunAsync()
    {
        Member("mc-nosy", "attack", "diff, quarantine", "findings");

        DiagnosisOutcome start = await run.StartAsync();

        Assert.Contains("Not used:\n  .claude/agents/mc-nosy.md: asks for quarantine", start.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ARepositorysMemberReplacesTheBuiltInOfItsNameAndOneOfTwoBuildersIsTheRepositorys()
    {
        Member("mc-adversary", "attack", "diff", "findings");
        Member("mc-smith", "build", "decision", "map-check");

        DiagnosisRoster roster = DiagnosisRoster.Load(run.Platform, MemberLibrary.Embedded(), run.Repo);

        DiagnosisMember adversary = roster.Find("mc-adversary") ?? throw new InvalidOperationException("gone");
        Assert.True(adversary is { FromRepository: true, Replaces: true });
        Assert.Equal("mc-smith", Assert.Single(roster.In("build")).Name);
        Assert.Contains("mc-smith from this repository does that", Assert.Single(roster.NotUsed), StringComparison.Ordinal);
    }

    [Fact]
    public void TwoMembersThatWouldBuildInOneCopyAreRefused()
    {
        Member("mc-smith", "build", "decision", "map-check");
        Member("mc-mason", "build", "decision", "map-check");

        MetaconcertException refused = Assert.Throws<MetaconcertException>(() => DiagnosisRoster.Load(run.Platform, MemberLibrary.Embedded(), run.Repo));

        Assert.Contains("only one may", refused.Message, StringComparison.Ordinal);
    }

    // The file's text is sent away as a prompt: one that is a link to somewhere else is not read.
    [Fact]
    public void AMemberFileThatLeadsOutOfTheRepositoryIsNotRead()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("a symbolic link needs a privilege on Windows.");

        string outside = Path.Combine(run.Root, "elsewhere.md");
        File.WriteAllText(outside, Text("mc-outside", "attack", "diff", "findings", "Read"));
        Directory.CreateDirectory(Path.Combine(run.Repo, ".claude", "agents"));
        File.CreateSymbolicLink(Path.Combine(run.Repo, ".claude", "agents", "mc-outside.md"), outside);

        DiagnosisRoster roster = DiagnosisRoster.Load(run.Platform, MemberLibrary.Embedded(), run.Repo);

        Assert.Null(roster.Find("mc-outside"));
        Assert.Contains("resolves outside the repository", Assert.Single(roster.NotUsed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MembersNobodyStaffsAreReportedAndNothingStandsInAsync()
    {
        string folder = Directory.CreateDirectory(Path.Combine(run.Root, "members")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "mc-observer.md"), Text("mc-observer", "intake", "raw-report", "symptom-brief", "Read"), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "mc-diagnostician.md"), Text("mc-diagnostician", "hypothesise", "symptom-brief, system-map", "hypothesis-ranking", "Read"), TestContext.Current.CancellationToken);

        DiagnosisOutcome start = await run.StartAsync(MemberLibrary.FromFolder(run.Platform, folder));
        await run.AnswerAsync(answer => answer with { Go = true });
        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1" });

        Assert.Contains("nobody runs the test", start.Text, StringComparison.Ordinal);
        run.AssertWaitsOn(PauseKind.TestFailed, asked);
        Assert.Contains("no member of this run runs tests", asked.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("--another-test", asked.Text, StringComparison.Ordinal);
        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Go = true });
        Assert.Contains("is over: no member of this run builds.", over.Text, StringComparison.Ordinal);
    }

    private void Member(string name, string phase, string receives, string produces, string tools = "Read") =>
        run.Write(Path.Combine(".claude", "agents", $"{name}.md"), Text(name, phase, receives, produces, tools));

    private static string Text(string name, string phase, string receives, string produces, string tools) => $"""
        ---
        name: {name}
        description: A member for tests.
        tools: {tools}
        model: sonnet
        ---

        ## MEMBRANE

            phase:     {phase}
            domain:    code
            receives:  {receives}
            never:     deliberation
            produces:  {produces}

        You test things.
        """;
}
