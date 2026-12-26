using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Model;
using Claustrum.Core.Process;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Reasoning;

// The whole path on the members built into the binary, with their real contracts, and answers written here.
public sealed class ReasoningPathTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("claustrum-home-").FullName;
    private readonly HomeRedirectPlatform platform;
    private readonly RunFolder folder;
    private readonly ScriptedMembers members = new();
    private readonly List<string> progress = [];

    public ReasoningPathTests()
    {
        platform = new HomeRedirectPlatform(home);
        folder = RunFolder.Create(platform);
    }

    public void Dispose() => TempTree.Delete(home);

    private Task<ReasoningOutcome> RunAsync(string? repository = null, string? focus = null, CancellationToken? cancellation = null)
    {
        MemberRunner runner = new(new Runner(platform, new BackendRegistry([members]), new ProcessRunner(platform)), folder) { ClosedFiles = ["/nowhere/plan.md"] };
        ReasoningPath path = new(MemberLibrary.Embedded(), runner, folder, line =>
        {
            lock (progress)
                progress.Add(line);
        });
        ReasoningRequest request = new(new SourceText("/nowhere/plan.md", "plan", "The whole plan."), focus, repository, Language: null, NotMine: false, "Claude");
        return path.RunAsync(request, cancellation ?? TestContext.Current.CancellationToken);
    }

    private string SplitWith(string from, string to) => (members.Answers["mc-splitter"][0] ?? "").Replace(from, to, StringComparison.Ordinal);

    private static string ReportOf(ReasoningOutcome outcome) => MapReport.Write(outcome.Map ?? throw new InvalidOperationException(outcome.Error));

    [Fact]
    public async Task EachReaderIsAskedAboutItsOwnPartOnlyAsync()
    {
        ReasoningOutcome outcome = await RunAsync(focus: "the evenings");

        Assert.Equal(RunStatus.Success, outcome.Status);
        Assert.Contains("<focus>\nthe evenings\n</focus>", members.BriefOf("mc-splitter"), StringComparison.Ordinal);

        string explorer = members.BriefOf("mc-explorer");
        Assert.Contains("People who work cannot come before six.", explorer, StringComparison.Ordinal);
        Assert.All(["MANGO", "PLUM", "FIG", "LIME", "permit", "evenings"], hidden => Assert.DoesNotContain(hidden, explorer, StringComparison.Ordinal));

        string critic = members.BriefOf("mc-critic");
        Assert.Contains("I1. Open on THURSDAY-MANGO evenings.", critic, StringComparison.Ordinal);
        Assert.All(["PLUM", "FIG", "LIME"], hidden => Assert.DoesNotContain(hidden, critic, StringComparison.Ordinal));

        string precedent = members.BriefOf("mc-precedent");
        Assert.Contains("I1. Open on THURSDAY-MANGO evenings.", precedent, StringComparison.Ordinal);
        Assert.All(["PLUM", "FIG", "LIME"], hidden => Assert.DoesNotContain(hidden, precedent, StringComparison.Ordinal));

        // It reads the whole text itself, so the parts are not handed to it as well.
        Assert.All(["MANGO", "LIME", "before six"], part => Assert.DoesNotContain(part, members.BriefOf("mc-premortem"), StringComparison.Ordinal));

        Assert.DoesNotContain("LIME", members.BriefOf("mc-verifier"), StringComparison.Ordinal);
        Assert.Contains("E1. Lend from a shop", members.BriefOf("mc-comparer"), StringComparison.Ordinal);
        Assert.Contains("P1. The librarian works", members.BriefOf("mc-comparer"), StringComparison.Ordinal);
        Assert.DoesNotContain("B1.", members.BriefOf("mc-comparer"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReportSortsWhatWasFoundAndUsesTheMapsNamesAsync()
    {
        string report = ReportOf(await RunAsync());

        Assert.Equal(
            """
            ## Metaconcert · The library on Thursdays

            **Problem:** People who work cannot come.

            **Idea:** Open the library on Thursday evenings.

            **Start from:** No relief for the librarian; Cold room, nobody to call; Does the insurance cover parents; Parents every week?; One evening is not a habit; A permit after all

            ### You had not considered it
            - **A shop instead.** Lend from a shop that closes late
            - **No relief for the librarian.** The librarian works every evening alone
            - **Cold room, nobody to call.** Nobody knows whom to call when the heating fails
            - **Does the insurance cover parents.** Nobody has asked whether the insurance covers parents
            - **Full room, no loans.** Thirty come and nobody borrows a book

            ### Only Claude said it
            - **Parents every week?** For the idea to hold: enough parents stay every week

            ### You touched it and left it there
            - **The school decides.** The school holds the keys

            ### The reasoning bends
            - **One evening is not a habit.** One good evening stands for every week

            ### Does not match the facts
            - **A permit after all.** A permit is needed

            Two readers who could not see each other made the same point: «Is it the hours?» and «Full room, no loans». They are similar models, so it counts for a little and proves nothing.

            **Already dealt with:** Is it the hours?; It fades after a season

            If you like, tell me which you had not seen, which you knew, which are beside the point, and which changed something: the names are enough, or the buttons in the map.
            """.ReplaceLineEndings("\n"),
            report);
    }

    [Fact]
    public async Task TheComparerStartsWithoutWaitingForTheReadersItDoesNotCompareAsync()
    {
        using ManualResetEventSlim comparing = new();
        bool waited = true;
        members.BeforeAnswering = member =>
        {
            if (member == "mc-comparer")
                comparing.Set();
            if (member == "mc-verifier")
                waited = comparing.Wait(TimeSpan.FromSeconds(20));
        };

        await RunAsync();

        Assert.True(waited, "the comparer never started while the verifier was still working");
    }

    [Theory]
    [InlineData("CLEAR", "LEAK")]
    [InlineData("People who work cannot come before six. [stated]", "Nobody can open the small library on THURSDAY-MANGO evenings after work.")]
    public async Task AProblemThatGivesTheIdeaAwayIsSplitOnceMoreAsync(string from, string to)
    {
        string good = SplitWith("I1. Open on", "I1. Open the small library on");
        members.Answers["mc-splitter"] = [good.Replace(from, to, StringComparison.Ordinal), good];

        ReasoningOutcome outcome = await RunAsync();

        Assert.Equal(2, outcome.Splits);
        Assert.False(outcome.Map?.Gaps.Leaked);
        Assert.Contains("<leaked>\nyes\n</leaked>", members.BriefOf("mc-splitter"), StringComparison.Ordinal);
        Assert.DoesNotContain("MANGO", members.BriefOf("mc-explorer"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProblemThatGivesItAwayTwiceIsSaidInTheReportAsync()
    {
        members.Answers["mc-splitter"] = [SplitWith("CLEAR", "LEAK")];

        ReasoningOutcome outcome = await RunAsync();

        Assert.Equal(2, members.Asked.Count(item => item.Member == "mc-splitter"));
        Assert.Contains("still let it be guessed", ReportOf(outcome), StringComparison.Ordinal);
    }

    // The second try is a gamble on a better split, not on having one.
    [Fact]
    public async Task ASecondSplitThatFailsLeavesTheFirstAsync()
    {
        members.Answers["mc-splitter"] = [SplitWith("CLEAR", "LEAK"), null];

        ReasoningOutcome outcome = await RunAsync();

        Assert.True(outcome.Map?.Gaps.Leaked);
        Assert.Contains("I1. Open on THURSDAY-MANGO evenings.", members.BriefOf("mc-critic"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASecondSplitWithNoIdeaDoesNotTakeTheFirstOnesPlaceAsync()
    {
        members.Answers["mc-splitter"] = [SplitWith("CLEAR", "LEAK"), "### KIND\nA note.\n### PROBLEM\nLate.\n### CONSTRAINTS\nnone\n### IDEA\nNO IDEA"];

        ReasoningOutcome outcome = await RunAsync();

        Assert.True(outcome.Map?.Gaps.Leaked);
        Assert.Contains("I1. Open on THURSDAY-MANGO evenings.", members.BriefOf("mc-critic"), StringComparison.Ordinal);
    }

    // A section left out twice stops nobody, and the person is told.
    [Theory]
    [InlineData("### CONSTRAINTS\n- One librarian.\n", "The text could not be divided cleanly")]
    [InlineData("### CLAIMS\nK1. \"No permit is needed\" [public]\n", "One part is missing: nobody checked the facts.")]
    public async Task ASectionThatIsNeverWrittenIsAskedForOnceMoreAndThenSaidAsync(string section, string sentence)
    {
        members.Answers["mc-splitter"] = [SplitWith(section, "")];

        ReasoningOutcome outcome = await RunAsync();
        string report = ReportOf(outcome);

        Assert.Equal(2, outcome.Splits);
        Assert.Contains(sentence, report, StringComparison.Ordinal);
        Assert.Contains("**A shop instead.**", report, StringComparison.Ordinal);
        Assert.Contains("**Parents every week?**", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnItemOfTheIdeaKeepsTheListItAnnouncesAsync()
    {
        members.Answers["mc-splitter"] = [SplitWith("I1. Open on THURSDAY-MANGO evenings.\n(put forward by REMARK-PLUM)", "I1. Open on THURSDAY-MANGO evenings, with:\n- volunteers GUAVA\n- an event\n\nREMARK-PLUM proposed it.\nI2. Ask for money.\n  REMARK-PLUM again")];

        await RunAsync();

        string critic = members.BriefOf("mc-critic");
        Assert.Contains("with:\n- volunteers GUAVA\n- an event\nI2. Ask for money.", critic, StringComparison.Ordinal);
        Assert.DoesNotContain("PLUM", critic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASplitWhoseSectionsCannotBeToldApartIsAskedForAgainAsync()
    {
        members.Answers["mc-splitter"] = ["### PROBLEM\na\n### PROBLEM\nb", .. members.Answers["mc-splitter"]];
        Assert.NotNull((await RunAsync()).Map);

        members.Answers["mc-splitter"] = [null];
        ReasoningOutcome outcome = await RunAsync();
        Assert.Equal(RunStatus.Failed, outcome.Status);
        Assert.StartsWith("mc-splitter: ", outcome.Error, StringComparison.Ordinal);
    }

    // What a run that was cut off "says" is its whole stream, the text under examination included (seen live, 2026-12-26).
    [Fact]
    public async Task AFailedMembersStreamIsNeverShownAsync()
    {
        members.Failure = "{\"type\":\"user\",\"message\":\"MANGO\"}\n{\"type\":\"assistant\"}";
        members.Answers["mc-splitter"] = [null];

        ReasoningOutcome outcome = await RunAsync();

        Assert.Equal("mc-splitter: it failed; --keep leaves its log", outcome.Error);
        Assert.All(progress, line => Assert.DoesNotContain("MANGO", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithNoIdeaNobodyElseIsStartedAsync()
    {
        members.Answers["mc-splitter"] = ["### KIND\nA note.\n### PROBLEM\nIt is late.\n### CONSTRAINTS\nnone stated\n### IDEA\nNO IDEA"];

        ReasoningOutcome outcome = await RunAsync();

        Assert.Equal((RunStatus.Success, null), (outcome.Status, outcome.Map));
        Assert.Equal(["mc-splitter"], members.Asked.Select(item => item.Member));
    }

    [Theory]
    [InlineData("[author-only]", "No facts were checked: the text holds none")]
    [InlineData("[repo]", "Facts about a repository were not checked")]
    public async Task FactsNobodyCanCheckAreSaidAndNotPaidForAsync(string where, string sentence)
    {
        members.Answers["mc-splitter"] = [SplitWith("[public]", where)];

        string report = ReportOf(await RunAsync());

        Assert.DoesNotContain(members.Asked, item => item.Member == "mc-verifier");
        Assert.Contains($"### Does not match the facts\n{sentence}", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyWhoChecksFactsWorksInTheRepositoryAsync()
    {
        string repository = Directory.CreateDirectory(Path.Combine(home, "code")).FullName;
        members.Answers["mc-splitter"] = [SplitWith("[public]", "[repo]")];

        ReasoningOutcome outcome = await RunAsync(repository);

        Assert.Equal(["mc-verifier"], members.Asked.Where(item => item.Cwd == repository).Select(item => item.Member));
        Assert.Contains($"<repo-path>\n{repository}\n</repo-path>", members.BriefOf("mc-verifier"), StringComparison.Ordinal);
        Assert.DoesNotContain("not checked", ReportOf(outcome), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(repository));
        Assert.All(members.Closed, closed => Assert.Equal(["/nowhere/plan.md"], closed));
    }

    // A heading with nothing under it reads as "clean"; one nobody looked under must say so.
    [Fact]
    public async Task AReaderThatGaveNoAnswerIsSaidAndTheOthersCountAsync()
    {
        members.Answers["mc-explorer"] = [null];
        members.Answers["mc-bias-reader"] = ["### FIRST\nB1"];

        ReasoningOutcome outcome = await RunAsync();
        string report = ReportOf(outcome);

        Assert.Contains("nobody worked on the problem without knowing the idea", report, StringComparison.Ordinal);
        Assert.Contains("### The reasoning bends\nOne part is missing: some findings could not be read.\n", report, StringComparison.Ordinal);
        Assert.Contains("**Full room, no loans.**", report, StringComparison.Ordinal);
        Assert.DoesNotContain("<exploration>", members.BriefOf("mc-comparer"), StringComparison.Ordinal);
        Assert.Equal(["mc-splitter", "mc-critic", "mc-groundwork", "mc-ordinary-day", "mc-precedent", "mc-premortem", "mc-verifier", "mc-comparer", "mc-mapper"], outcome.Answered);
    }

    [Fact]
    public async Task WithoutTheComparerNothingIsCalledUnseenAsync()
    {
        members.Answers["mc-comparer"] = [null];

        string report = ReportOf(await RunAsync());

        Assert.Contains("the findings were not compared with the text", report, StringComparison.Ordinal);
        Assert.Contains("### Other findings\n- **A shop instead.**", report, StringComparison.Ordinal);
        Assert.DoesNotContain("You had not considered it", report, StringComparison.Ordinal);
        Assert.DoesNotContain("You touched it", report, StringComparison.Ordinal);
    }

    // An empty "not considered" says the person thought of everything: only somebody who looked may say it.
    [Theory]
    [InlineData("mc-comparer", "")]
    [InlineData("mc-comparer", "All of these were considered.")]
    [InlineData("mc-explorer,mc-critic,mc-precedent,mc-premortem,mc-ordinary-day,mc-groundwork", null)]
    [InlineData("mc-explorer,mc-critic,mc-precedent,mc-premortem,mc-ordinary-day,mc-groundwork", "I stop here.")]
    public async Task NothingIsCalledConsideredWhenNobodyComparedItAsync(string failing, string? answer)
    {
        foreach (string member in failing.Split(','))
            members.Answers[member] = [answer];

        string report = ReportOf(await RunAsync());

        Assert.DoesNotContain("You had not considered it", report, StringComparison.Ordinal);
        Assert.Contains("One part is missing", report, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("### WRONG OR SHAKY\nnone\n### FIRST\nnone\n### HOLDS\nnone\n### NOT CHECKED\nK1: every page refused to open", "One part is missing: nobody checked the facts.")]
    [InlineData("I could not open any page.", "One part is missing: nobody checked the facts.")]
    [InlineData("### WRONG OR SHAKY\nnone\n### FIRST\nnone\n### HOLDS\nK1: the law says so\n### NOT CHECKED\nnone", "These readers found nothing here. That does not mean nothing is there.")]
    [InlineData("### WRONG OR SHAKY\nnone\n### FIRST\nnone\n### HOLDS\nK2: yes\n### NOT CHECKED\nK1", "Not everything was checked: for some claims there was no way to.")]
    public async Task FactsReadAsFineOnlyWhenSomebodySettledThemAsync(string answer, string sentence)
    {
        members.Answers["mc-verifier"] = [answer];

        Assert.Contains($"### Does not match the facts\n{sentence}\n", ReportOf(await RunAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReaderWhoMustNotKnowTheIdeaCanSayItWasGivenAwayAsync()
    {
        members.Answers["mc-explorer"] = [$"LEAK\n{members.Answers["mc-explorer"][0]}"];

        Assert.Contains("still let it be guessed", ReportOf(await RunAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenEveryReaderFailsThereIsNoReportAsync()
    {
        foreach (string reader in new[] { "mc-explorer", "mc-critic", "mc-precedent", "mc-premortem", "mc-ordinary-day", "mc-groundwork", "mc-bias-reader", "mc-verifier" })
            members.Answers[reader] = [null];

        ReasoningOutcome outcome = await RunAsync();

        Assert.Equal((RunStatus.Failed, null), (outcome.Status, outcome.Map));
        Assert.DoesNotContain(members.Asked, item => item.Member is "mc-comparer" or "mc-mapper");
    }

    [Fact]
    public async Task AMapThatCannotBeDrawnIsAskedForOnceMoreAndThenDoneWithoutAsync()
    {
        string?[] good = members.Answers["mc-mapper"];
        members.Answers["mc-mapper"] = ["### MAP\nSorry.", .. good];
        Assert.True((await RunAsync()).Map?.Plan.Drawn);

        members.Answers["mc-mapper"] = ["### MAP\n{ \"title\": "];
        ReasoningOutcome outcome = await RunAsync();
        string report = ReportOf(outcome);

        Assert.False(outcome.Map?.Plan.Drawn);
        Assert.Contains("The steps of the reasoning were not drawn", report, StringComparison.Ordinal);
        Assert.Contains("**Problem:** People who work cannot come before six.\n", report, StringComparison.Ordinal);
        Assert.Contains("- **Lend from a shop that closes late.**", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledRunStartsNobodyElseAsync()
    {
        using CancellationTokenSource cancelling = new();
        members.BeforeAnswering = _ => cancelling.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(cancellation: cancelling.Token));

        Assert.Equal(["mc-splitter"], members.Asked.Select(item => item.Member));
    }

    [Fact]
    public async Task ForgettingARunLeavesOnlyReceiptsThatQuoteNobodyAsync()
    {
        await RunAsync();
        folder.Forget();

        Assert.Equal([folder.Receipts], Directory.EnumerateFileSystemEntries(folder.Path));
        string receipts = await File.ReadAllTextAsync(folder.Receipts, TestContext.Current.CancellationToken);
        Assert.Equal(11, receipts.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.All(["MANGO", "LIME", "librarian", "Thursday"], text => Assert.DoesNotContain(text, receipts, StringComparison.Ordinal));
    }

    [Fact]
    public void AMemberSetThatCannotDoTheWholePathIsRefusedBeforeAnythingRuns()
    {
        MemberLibrary embedded = MemberLibrary.Embedded();
        MemberLibrary without = embedded with { Members = embedded.Members.Where(member => member.Key != "mc-comparer").ToDictionary() };

        MetaconcertException refused = Assert.Throws<MetaconcertException>(() =>
            new ReasoningPath(without, new MemberRunner(new Runner(platform, new BackendRegistry([members]), new ProcessRunner(platform)), folder), folder, _ => { }));

        Assert.Contains("'phase: compare'", refused.Message, StringComparison.Ordinal);
    }
}
