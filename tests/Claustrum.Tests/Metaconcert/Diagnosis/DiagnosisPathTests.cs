using System.Text.RegularExpressions;
using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Model;
using Claustrum.Core.Process;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The whole path on the members built into the binary, with their real contracts, and answers written in Answers.
public sealed partial class DiagnosisPathTests : IDisposable
{
    private static readonly string[] fromThePerson = ["HUNCH-MANGO", "ESTIMATE-SLOE"];
    private static readonly string[] fromTheReportOnly = ["SUSPICION-GUAVA", "QUARANTINE-KIWI"];
    private static readonly string[] theDiagnosticiansReasons = ["MECHANISM-", "PRIOR-DATE", "COST-PLANTAIN"];
    private static readonly string[] rejected = ["REJECTED-PLUM", "REJECTED-PAPAYA"];
    private static readonly string[] theBuildersAccount = ["ACCOUNT-CHARD", "DELTA-LEEK", "UNMET-SORREL", "ATTACKME-RADISH"];

    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    [Fact]
    public async Task AWholeRunStopsAtEachQuestionAndEndsWithTheChangeOnItsBranchAsync()
    {
        string before = run.Checkout();

        DiagnosisOutcome start = await run.StartAsync();
        run.AssertWaitsOn(PauseKind.Start, start);
        Assert.Contains($"A change, if one is built, is left on the branch metaconcert/{run.RunId}.", start.Text, StringComparison.Ordinal);
        Assert.Empty(run.Crew.Asked);

        DiagnosisOutcome choice = await run.AnswerAsync(answer => answer with { Go = true, Hunch = "HUNCH-MANGO it is the loop", Estimate = "ESTIMATE-SLOE one hour" });
        run.AssertWaitsOn(PauseKind.Choose, choice);
        Assert.Contains("1. The sum starts from minus one instead of zero CHOSEN-LIME", choice.Text, StringComparison.Ordinal);
        Assert.Contains("2. The loop stops one item early", choice.Text, StringComparison.Ordinal);
        Assert.Contains("as hypothesis 2 would not explain", choice.Text, StringComparison.Ordinal);
        Assert.Contains("HUNCH-MANGO", choice.Text, StringComparison.Ordinal);
        Assert.Contains("SUSPICION-GUAVA", choice.Text, StringComparison.Ordinal);
        Assert.Contains("ASSUMED-OLIVE", choice.Text, StringComparison.Ordinal);
        Assert.Contains("FORECAST-YAM", choice.Text, StringComparison.Ordinal);
        Assert.Contains("--test <1|2|3|none> --same-as <1-3|none>", choice.Text, StringComparison.Ordinal);

        DiagnosisOutcome questions = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        run.AssertWaitsOn(PauseKind.Questions, questions);
        Assert.Contains("Evidence for it: a test ran and left it standing.", questions.Text, StringComparison.Ordinal);
        Assert.Contains("CRITERION-KALE", questions.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-builder"));

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true, Answers = "WORDS-QUINCE print zero" });

        // `reconcile` is this report and no pause.
        Assert.False(done.Waiting);
        Assert.Equal(RunStatus.Success, done.Status);
        Assert.StartsWith($"Diagnosis {run.RunId} is done. Nothing is required of you.", done.Text, StringComparison.Ordinal);
        Assert.Contains("FINDING-BEET", done.Text, StringComparison.Ordinal);
        Assert.Contains("DELTA-LEEK", done.Text, StringComparison.Ordinal);
        Assert.Contains("UNMET-SORREL", done.Text, StringComparison.Ordinal);
        Assert.Contains("Who was right: diverged", done.Text, StringComparison.Ordinal);
        Assert.Contains("WORDS-QUINCE print zero", run.Crew.Briefs("mc-builder")[0], StringComparison.Ordinal);
        Assert.Contains("WORDS-QUINCE print zero", run.Crew.Briefs("mc-adversary")[0], StringComparison.Ordinal);

        string branch = $"metaconcert/{run.RunId}";
        Assert.Equal(run.Base, TestGit.RevParse(run.Repo, $"{branch}^"));
        Assert.Equal("total.sh", TestGit.Run(run.Repo, "diff", "--name-only", run.Base, branch));
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"{branch}:total.sh"));
        Assert.Equal(before, run.Checkout());

        string ledger = await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken);
        Assert.All(
            [
                $"· diagnosis · {run.RunId}\n", "- task: bug.md\n", "- mode: A\n", "- verdict: diverged\n", "- human estimate:\n  > ESTIMATE-SLOE one hour\n",
                "- findings by severity: minor 1\n", "- model-delta:\n  > - DELTA-LEEK", "  > median FORECAST-YAM",
                "- tests run: \"The sum starts from minus one instead of zero CHOSEN-LIME\": stood\n",
                $"- result: branch {branch} at {TestGit.RevParse(run.Repo, branch)}\n", "- ended: after the attack\n", "mc-builder",
            ],
            line => Assert.Contains(line, ledger, StringComparison.Ordinal));
        // The ledger is read by whoever comes next: it holds no hunch.
        Assert.DoesNotContain("HUNCH-MANGO", ledger, StringComparison.Ordinal);

        Assert.Equal(done.Text, (await run.ContinueAsync()).Text);
        Assert.Equal(done.Text, run.NewPath().Show(run.RunId).Text);
        Assert.Equal(1, run.Crew.Times("mc-adversary"));

        await run.ForgetAsync();
        Assert.False(Directory.Exists(Path.Combine(run.Home, ".claustrum", "checkouts", Path.GetFileName(done.Text.Split(' ')[1]))));
        Assert.Equal([Path.GetFullPath(run.Repo)], TestGit.WorktreePaths(run.Repo).Select(Path.GetFullPath));
        Assert.Contains(branch, TestGit.Branches(run.Repo));
        Assert.Throws<MetaconcertException>(() => run.NewPath().Show(run.RunId));
    }

    [Fact]
    public async Task EachMemberIsSentItsOwnPiecesAndNothingElseAsync()
    {
        await run.ToTheQuestionsAsync();
        await run.AnswerAsync(answer => answer with { Go = true });

        string[] members = ["mc-observer", "mc-cartographer", "mc-signature", "mc-diagnostician", "mc-historian", "mc-falsify", "mc-oracle", "mc-builder", "mc-adversary"];
        Assert.Equal(members.Order(), run.Crew.Asked.Select(item => item.Member).Order());
        string Sent(string member) => run.Crew.Briefs(member).Single();

        Assert.All(members, member => Lacks(Sent(member), fromThePerson));
        Assert.Contains("SUSPICION-GUAVA", Sent("mc-observer"), StringComparison.Ordinal);
        Assert.All(members.Except(["mc-observer"]), member => Lacks(Sent(member), fromTheReportOnly));
        Assert.All(members.Except(["mc-diagnostician"]), member => Lacks(Sent(member), [.. rejected, .. theDiagnosticiansReasons]));
        Assert.All(members, member => Lacks(Sent(member), theBuildersAccount));

        string falsify = Sent("mc-falsify");
        Assert.Contains("TEST-CHERRY", falsify, StringComparison.Ordinal);
        Assert.Contains("it prints -1", falsify, StringComparison.Ordinal);
        Assert.DoesNotMatch(Code(), falsify);
        Lacks(falsify, ["CHOSEN-LIME", "PREDICTS-PEAR", "SYMPTOM-SLOE", "MAP-ELDER"]);
        Lacks(Sent("mc-diagnostician"), ["FORECAST-YAM"]);

        string builder = Sent("mc-builder");
        Assert.All(["CHOSEN-LIME", "PREDICTS-PEAR", "MAP-ELDER", "CRITERION-KALE", "CONVENTION-ROWAN"], piece => Assert.Contains(piece, builder, StringComparison.Ordinal));
        Lacks(builder, ["TEST-CHERRY", "OBSERVED-MEDLAR", "FORECAST-YAM"]);

        string attack = Sent("mc-adversary");
        Assert.All(["+total=0", "-total=-1", "CRITERION-KALE", "CHOSEN-LIME"], piece => Assert.Contains(piece, attack, StringComparison.Ordinal));
        Lacks(Sent("mc-oracle"), ["+total=0", "TEST-CHERRY"]);

        // The report says what is suspected and the ledger what earlier runs found: closed where they lie and in the copy.
        string report = Path.Combine(run.Repo, "bug.md");
        Assert.All(run.Crew.Asked, item =>
        {
            Assert.Contains(report, item.Closed);
            Assert.Contains(Path.Combine(run.Copy, "bug.md"), item.Closed);
            Assert.Contains(Path.Combine(run.Copy, ".metaconcert", "ledger.md"), item.Closed);
        });
    }

    [Theory]
    [InlineData(nameof(PauseKind.Start))]
    [InlineData(nameof(PauseKind.Choose))]
    [InlineData(nameof(PauseKind.Questions))]
    [InlineData(nameof(PauseKind.TestFailed))]
    [InlineData(nameof(PauseKind.Inconclusive))]
    [InlineData(nameof(PauseKind.MapWrong))]
    [InlineData(nameof(PauseKind.MapUnclear))]
    public async Task ARunStopsAtEachPauseAsync(string pause)
    {
        PauseKind at = Enum.Parse<PauseKind>(pause);
        await ReachAsync(at);
        Assert.Equal(at, run.State().Pause?.Kind);
        int started = run.Crew.Asked.Count;

        DiagnosisOutcome stopped = await run.AnswerAsync(answer => answer with { Stop = true });

        Assert.False(stopped.Waiting);
        Assert.Equal(RunStatus.Success, stopped.Status);
        Assert.Equal(started, run.Crew.Asked.Count);
        Assert.DoesNotContain(TestGit.Branches(run.Repo), branch => branch.StartsWith("metaconcert", StringComparison.Ordinal));
        if (at == PauseKind.Start)
        {
            // Nothing ran, so nothing is kept and nothing is written in the repository.
            Assert.Contains("stopped before anything ran", stopped.Text, StringComparison.Ordinal);
            Assert.False(Directory.Exists(run.RunPath));
            Assert.False(Directory.Exists(Path.Combine(run.Repo, ".metaconcert")));
            return;
        }

        Assert.Contains("is over: you stopped it.", stopped.Text, StringComparison.Ordinal);
        Assert.Contains("- ended: you stopped it\n", await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        // After a builder, the change is in the copy alone, and the report says so.
        Assert.Contains(
            at is PauseKind.MapWrong or PauseKind.MapUnclear ? $"The builder's change is on no branch. The copy in {run.Copy} holds 1 file" : "No change was made.",
            stopped.Text, StringComparison.Ordinal);
    }

    private async Task ReachAsync(PauseKind pause)
    {
        if (pause == PauseKind.Start)
            await run.StartAsync();
        else if (pause == PauseKind.Choose)
            await run.ToTheChoiceAsync();
        else if (pause is PauseKind.TestFailed or PauseKind.Inconclusive)
        {
            run.Crew.Answers["mc-falsify"] = [Answers.Observed(pause == PauseKind.Inconclusive ? "NONE" : "NOT-RUN")];
            await run.ToTheChoiceAsync();
            await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
        }
        else
        {
            if (pause == PauseKind.MapWrong)
                run.Crew.Answers["mc-builder"] = [Answers.MapWrong];
            if (pause == PauseKind.MapUnclear)
                run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("HELD", "Perhaps.", StringComparison.Ordinal)];
            await run.ToTheQuestionsAsync();
            if (pause != PauseKind.Questions)
                await run.AnswerAsync(answer => answer with { Go = true });
        }
    }

    [Fact]
    public async Task ChoosingNoneEndsTheRunWithNoTestAsync()
    {
        await run.ToTheChoiceAsync();

        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Test = "none" });

        Assert.Contains("is over: you chose no hypothesis to test.", over.Text, StringComparison.Ordinal);
        Assert.Contains("Who was right: unresolved", over.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-falsify"));
    }

    // "I don't know" is an answer and no suspicion: nothing is compared with it, and the report's own claim stands in its place.
    [Fact]
    public async Task APersonWhoDoesNotKnowNamesNoSuspicionAsync()
    {
        DiagnosisOutcome choice = await run.ToTheChoiceAsync(hunch: "I don't know", estimate: "boh");

        Assert.Contains("You named no suspicion.", choice.Text, StringComparison.Ordinal);
        Assert.Contains("You gave no estimate of the cost.", choice.Text, StringComparison.Ordinal);
        Assert.Contains("says the same thing as what the report claims", choice.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Folder.Pieces.Held().Keys, name => name is "hunch" or "human-estimate");

        await run.AnswerAsync(answer => answer with { Test = "none", SameAs = "none" });
        Assert.Contains("- mode: B\n", await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATestThatRepeatsWhatThePersonSuspectsStopsAndAsksAsync(bool send)
    {
        const string suspected = "the grocer typed the seed value wrong on purpose yesterday evening";
        run.Crew.Answers["mc-diagnostician"] = [Answers.Ranking.Replace("TEST-CHERRY", $"# {suspected}", StringComparison.Ordinal)];
        await run.ToTheChoiceAsync(hunch: $"I think {suspected}");

        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });

        run.AssertWaitsOn(PauseKind.HeldPassage, asked);
        Assert.Contains(suspected, asked.Text, StringComparison.Ordinal);
        Assert.Contains("what you said you suspect", asked.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-falsify"));
        // The member wrote the words too; the person's own sentence is what the state may not hold.
        Assert.DoesNotContain("I think", await File.ReadAllTextAsync(Path.Combine(run.RunPath, "state.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        DiagnosisOutcome next = await run.AnswerAsync(answer => send ? answer with { Go = true } : answer with { Stop = true });

        if (!send)
        {
            Assert.Contains("is over: you stopped it.", next.Text, StringComparison.Ordinal);
            Assert.Equal(0, run.Crew.Times("mc-falsify"));
            return;
        }

        run.AssertWaitsOn(PauseKind.Questions, next);
        Assert.Contains(suspected, run.Crew.Briefs("mc-falsify").Single(), StringComparison.Ordinal);
        Assert.Contains("a passage of a held piece was sent to a member, by your leave", run.State().Defects);
    }

    // Seen live 2026-12-26: the builder says what it found of a criterion in the criterion's own words, and the attack gets the criteria.
    [Fact]
    public async Task ABuildersAccountThatQuotesItsInstructionsStopsNothingAsync()
    {
        const string quoted = "the total of no numbers at all is a plain zero";
        run.Crew.Answers["mc-oracle"] = [$"{Answers.Criteria}\nIs it settled that {quoted}?"];
        run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("- DELTA-LEEK", $"- Nothing says that {quoted}.\n- DELTA-LEEK", StringComparison.Ordinal)];
        await run.ToTheChoiceAsync();
        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.StartsWith($"Diagnosis {run.RunId} is done.", done.Text, StringComparison.Ordinal);
        Assert.Contains(quoted, run.Crew.Briefs("mc-adversary")[0], StringComparison.Ordinal);
        Assert.DoesNotContain("DELTA-LEEK", run.Crew.Briefs("mc-adversary")[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatCannotBeDiagnosedIsRefusedBeforeAnythingIsWrittenAsync()
    {
        string plain = Directory.CreateDirectory(Path.Combine(run.Root, "plain")).FullName;
        await File.WriteAllTextAsync(Path.Combine(plain, "bug.md"), "A bug.", TestContext.Current.CancellationToken);
        DiagnosisRequest outside = new(Path.Combine(plain, "bug.md"), plain, 60);

        MetaconcertException noCheckout = await Assert.ThrowsAsync<MetaconcertException>(() =>
            run.NewPath().StartAsync(outside, MemberLibrary.Embedded(), TestContext.Current.CancellationToken));
        Assert.Contains("is not in a git checkout", noCheckout.Message, StringComparison.Ordinal);

        TestGit.Init(plain);
        MetaconcertException noCommit = await Assert.ThrowsAsync<MetaconcertException>(() =>
            run.NewPath().StartAsync(outside, MemberLibrary.Embedded(), TestContext.Current.CancellationToken));
        Assert.Contains("has no commit yet", noCommit.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(run.Home, ".claustrum", "metaconcert")));
    }

    // The members' copy inside the person's checkout would be theirs to be confused by, and the closed files open again.
    [Fact]
    public async Task AHomeInsideTheRepositoryIsRefusedAndLeavesNoRunAsync()
    {
        string home = Directory.CreateDirectory(Path.Combine(run.Repo, ".home")).FullName;
        Runner runner = new(
            new HomeRedirectPlatform(home), new BackendRegistry([run.Crew]), new ProcessRunner(run.Platform));
        DiagnosisPath path = new(new HomeRedirectPlatform(home), runner, backendConfig: null, _ => { });

        MetaconcertException refused = await Assert.ThrowsAsync<MetaconcertException>(() => path.StartAsync(
            new DiagnosisRequest(Path.Combine(run.Repo, "bug.md"), run.Repo, 60), MemberLibrary.Embedded(), TestContext.Current.CancellationToken));

        Assert.Contains("point CLAUSTRUM_HOME outside the repository", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(home, ".claustrum", "metaconcert")));
    }

    private static void Lacks(string brief, string[] markers) => Assert.All(markers, marker => Assert.DoesNotContain(marker, brief, StringComparison.Ordinal));

    [GeneratedRegex(@"\bH[0-9]{1,2}\b")]
    private static partial Regex Code();
}
