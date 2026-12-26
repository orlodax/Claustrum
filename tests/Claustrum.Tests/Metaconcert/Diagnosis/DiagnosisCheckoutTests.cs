using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The person's checkout, their branches, and what `forget` may delete.
public sealed class DiagnosisCheckoutTests : IDisposable
{
    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    [Fact]
    public async Task NothingOfThePersonsMovesWhateverAMemberDoesInTheCopyAsync()
    {
        run.Write("total.sh", Answers.Broken + "# not committed\n");
        run.Write("staged.txt", "staged\n");
        TestGit.Run(run.Repo, "add", "staged.txt");
        run.Write("notes.txt", "mine\n");
        string before = run.Checkout();
        run.Crew.Does["mc-falsify"] = cwd => TestGit.Run(cwd, "checkout", "-q", "release");
        run.Crew.Does["mc-builder"] = cwd =>
        {
            TestGit.Run(cwd, "checkout", "-q", "release");
            File.WriteAllText(Path.Combine(cwd, "total.sh"), Answers.Fixed);
        };
        DiagnosisOutcome start = await run.StartAsync();
        Assert.All(["total.sh", "staged.txt", "notes.txt"], path => Assert.Contains($"  {path}\n", start.Text, StringComparison.Ordinal));
        await run.AnswerAsync(answer => answer with { Go = true });
        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });

        // The run waits: the branch the test checked out is free again.
        Assert.NotEqual(0, TestGit.Try(run.Copy, "symbolic-ref", "-q", "HEAD").ExitCode);

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("is done", done.Text, StringComparison.Ordinal);
        Assert.Equal(before, run.Checkout());
        Assert.Equal(run.Base, TestGit.RevParse(run.Repo, $"metaconcert/{run.RunId}^"));
        // The copy was cut from the commit: the person's uncommitted line is in nothing the members made.
        Assert.DoesNotContain("not committed", TestGit.Run(run.Repo, "show", $"metaconcert/{run.RunId}:total.sh"), StringComparison.Ordinal);
    }

    // "Detached after every step so that the branch is free to the person while the run waits" (NOTES.md "The copy").
    [Theory]
    [InlineData("mc-falsify")]
    [InlineData("mc-builder")]
    public async Task ABranchAMemberCheckedOutIsFreeAgainAfterACancelAsync(string member)
    {
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        run.Crew.Does[member] = cwd =>
        {
            TestGit.Run(cwd, "checkout", "-q", "release");
            File.WriteAllText(Path.Combine(cwd, "half.txt"), "half\n");
            cancel.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await run.ToTheChoiceAsync();
            await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" }, cancel.Token);
            await run.AnswerAsync(answer => answer with { Go = true }, cancel.Token);
        });

        // The builder's half-made change is freed from the branch, not thrown away.
        if (member == "mc-builder")
            Assert.True(File.Exists(Path.Combine(run.Copy, "half.txt")));
        (int exit, _, string error) = TestGit.Try(run.Repo, "switch", "release");
        Assert.True(exit == 0, error);
    }

    [Fact]
    public async Task ACommitAMemberMadeInTheCopyEndsOnTheRunsBranchOnTopOfTheBaseAsync()
    {
        run.Crew.Does["mc-builder"] = cwd =>
        {
            File.WriteAllText(Path.Combine(cwd, "total.sh"), Answers.Fixed);
            TestGit.Run(cwd, "commit", "-q", "-a", "-m", "a member's own commit");
        };
        string before = run.Checkout();
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Equal(before, run.Checkout());
        Assert.Equal(run.Base, TestGit.RevParse(run.Repo, $"metaconcert/{run.RunId}^"));
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"metaconcert/{run.RunId}:total.sh"));
        Assert.Contains("HEAD was not where the run left it", done.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABranchNamedMetaconcertLeavesRoomUnderAnotherNameAsync()
    {
        TestGit.Run(run.Repo, "branch", "metaconcert", "release");
        string theirs = TestGit.RevParse(run.Repo, "metaconcert");

        DiagnosisOutcome start = await run.StartAsync();
        Assert.Contains($"left on the branch metaconcert-{run.RunId}.", start.Text, StringComparison.Ordinal);
        await ToTheEndAsync();

        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"metaconcert-{run.RunId}:total.sh"));
        Assert.Equal(theirs, TestGit.RevParse(run.Repo, "metaconcert"));
    }

    [Fact]
    public async Task ABranchSomebodyMadeUnderTheRunsNameIsNotMovedAsync()
    {
        await run.ToTheQuestionsAsync();
        TestGit.Run(run.Repo, "branch", $"metaconcert/{run.RunId}", "release");
        string theirs = TestGit.RevParse(run.Repo, "release");

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Equal(theirs, TestGit.RevParse(run.Repo, $"metaconcert/{run.RunId}"));
        Assert.Contains($"The change is on the branch metaconcert-{run.RunId}", done.Text, StringComparison.Ordinal);
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"metaconcert-{run.RunId}:total.sh"));
    }

    [Fact]
    public async Task WhenEveryNameIsTakenTheRunIsRefusedANameAsync()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        DiagnosisWorktree tree = new(run.Platform, run.Repo, Path.Combine(run.Root, "copy"), run.Base);
        Assert.Equal("metaconcert/r1", await tree.FreeBranchAsync("r1", token));
        // Some file systems tell no case apart, so a name that differs only there is taken.
        TestGit.Run(run.Repo, "branch", "Metaconcert", run.Base);
        Assert.Equal("metaconcert-r1", await tree.FreeBranchAsync("r1", token));
        TestGit.Run(run.Repo, "branch", "metaconcert-r1/x", run.Base);
        Assert.Equal("metaconcert-run-r1", await tree.FreeBranchAsync("r1", token));
        TestGit.Run(run.Repo, "branch", "metaconcert-run-r1", run.Base);

        MetaconcertException refused = await Assert.ThrowsAsync<MetaconcertException>(() => tree.FreeBranchAsync("r1", token));

        Assert.Contains("in the way of every name", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedCommitLeavesTheChangeInTheCopyAndForgetWantsToBeToldAsync()
    {
        TestGit.WriteHook(run.Repo, "pre-commit", "echo HOOK-SAYS-NO >&2; exit 1");
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("The change is on no branch, since git refused the commit:\n    HOOK-SAYS-NO", done.Text, StringComparison.Ordinal);
        Assert.Contains("+total=0", run.Crew.Briefs("mc-adversary").Single(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestGit.Branches(run.Repo), branch => branch.StartsWith("metaconcert", StringComparison.Ordinal));
        MetaconcertException kept = await Assert.ThrowsAsync<MetaconcertException>(() => run.ForgetAsync());
        Assert.Contains("1 file changed and not committed", kept.Message, StringComparison.Ordinal);
        Assert.Equal(Answers.Fixed, await File.ReadAllTextAsync(Path.Combine(run.Copy, "total.sh"), TestContext.Current.CancellationToken));
    }

    // The change is in the copy and nowhere else: what the attack did there must not stay mixed into it.
    [Fact]
    public async Task AfterTheAttackOnARefusedCommitTheCopyIsWhatTheBuilderLeftAsync()
    {
        TestGit.WriteHook(run.Repo, "pre-commit", "exit 1");
        run.Crew.Does["mc-builder"] = cwd =>
        {
            File.WriteAllText(Path.Combine(cwd, "total.sh"), Answers.Fixed);
            File.WriteAllText(Path.Combine(cwd, "helper.sh"), "helper\n");
        };
        run.Crew.Does["mc-adversary"] = cwd =>
        {
            File.WriteAllText(Path.Combine(cwd, "total.sh"), "sabotaged\n");
            File.WriteAllText(Path.Combine(cwd, "attack.log"), "tried\n");
            File.Delete(Path.Combine(cwd, "helper.sh"));
            File.Delete(Path.Combine(cwd, "AGENTS.md"));
        };
        await run.ToTheQuestionsAsync();

        await run.AnswerAsync(answer => answer with { Go = true });

        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.Equal(Answers.Fixed, await File.ReadAllTextAsync(Path.Combine(run.Copy, "total.sh"), token));
        Assert.Equal("helper\n", await File.ReadAllTextAsync(Path.Combine(run.Copy, "helper.sh"), token));
        Assert.True(File.Exists(Path.Combine(run.Copy, "AGENTS.md")));
        Assert.False(File.Exists(Path.Combine(run.Copy, "attack.log")));
    }

    [Fact]
    public async Task ForgetDoesNotLoseAnUncommittedChangeUntoldAsync()
    {
        run.Crew.Answers["mc-builder"] = [Answers.MapWrong];
        await run.ToTheQuestionsAsync();
        await run.AnswerAsync(answer => answer with { Go = true });
        string copy = run.Copy;

        MetaconcertException kept = await Assert.ThrowsAsync<MetaconcertException>(() => run.ForgetAsync());
        Assert.Contains("--discard-change", kept.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(copy, "total.sh")));
        Assert.True(Directory.Exists(run.RunPath));

        await run.ForgetAsync(discard: true);

        Assert.False(Directory.Exists(run.RunPath));
        Assert.False(Directory.Exists(copy));
        Assert.Single(TestGit.WorktreePaths(run.Repo));
    }

    // Before anything was built, what differs in the copy is what a test left behind.
    [Fact]
    public async Task ForgetBeforeABuildNeedsNoLeaveForWhatATestLeftAsync()
    {
        run.Crew.Does["mc-falsify"] = cwd => File.WriteAllText(Path.Combine(cwd, "trace.log"), "left\n");
        await run.ToTheChoiceAsync();
        run.Crew.Answers["mc-falsify"] = [Answers.Observed("NONE")];
        run.AssertWaitsOn(PauseKind.Inconclusive, await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" }));
        Assert.True(File.Exists(Path.Combine(run.Copy, "trace.log")));

        await run.ForgetAsync();

        Assert.False(Directory.Exists(run.RunPath));
        Assert.Single(TestGit.WorktreePaths(run.Repo));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommitMadeInTheCopyOnNoBranchIsPutOnOneByForgetAsync(bool discard)
    {
        await run.ToTheQuestionsAsync();
        await run.AnswerAsync(answer => answer with { Go = true });
        await File.WriteAllTextAsync(Path.Combine(run.Copy, "mine.txt"), "by hand\n", TestContext.Current.CancellationToken);
        TestGit.Run(run.Copy, "add", "mine.txt");
        TestGit.Run(run.Copy, "commit", "-q", "-m", "by hand");
        string mine = TestGit.Head(run.Copy);

        string said = await run.ForgetAsync(discard);

        Assert.Contains($"it is now on metaconcert-{run.RunId}.", said, StringComparison.Ordinal);
        Assert.Equal(mine, TestGit.RevParse(run.Repo, $"metaconcert-{run.RunId}"));
        Assert.Contains($"metaconcert/{run.RunId}", TestGit.Branches(run.Repo));
    }

    [Fact]
    public async Task ACopyGitCannotReadIsNotDeletedUntoldAfterABuildAsync()
    {
        run.Crew.Answers["mc-builder"] = [Answers.MapWrong];
        await run.ToTheQuestionsAsync();
        await run.AnswerAsync(answer => answer with { Go = true });
        string copy = run.Copy;
        File.Delete(Path.Combine(copy, ".git"));

        MetaconcertException kept = await Assert.ThrowsAsync<MetaconcertException>(() => run.ForgetAsync());

        Assert.Contains("cannot be ruled out", kept.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(copy, "total.sh")));
        await run.ForgetAsync(discard: true);
        Assert.False(Directory.Exists(copy));
    }

    [Fact]
    public async Task AFolderInTheWayThatIsNotTheRunsIsMovedAsideAndNeverDeletedAsync()
    {
        await run.ToTheChoiceAsync();
        string copy = run.Copy;
        TempTree.Delete(copy);
        Directory.CreateDirectory(copy);
        await File.WriteAllTextAsync(Path.Combine(copy, "precious.txt"), "not the run's\n", TestContext.Current.CancellationToken);

        run.AssertWaitsOn(PauseKind.Questions, await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" }));

        Assert.True(File.Exists(Path.Combine($"{copy}.aside-1", "precious.txt")));
        MetaconcertException kept = await Assert.ThrowsAsync<MetaconcertException>(() => run.ForgetAsync());
        Assert.Contains($"{copy}.aside-1", kept.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine($"{copy}.aside-1", "precious.txt")));
        await run.ForgetAsync(discard: true);
        Assert.False(Directory.Exists($"{copy}.aside-1"));
    }

    // What a git that was killed leaves behind would stop every later command of the run.
    [Fact]
    public async Task TheLocksAKilledGitLeftAreClearedBeforeTheRunGoesOnAsync()
    {
        await run.ToTheQuestionsAsync();
        string gitDir = TestGit.Run(run.Copy, "rev-parse", "--absolute-git-dir");
        Directory.CreateDirectory(Path.Combine(run.Repo, ".git", "refs", "heads", "metaconcert"));
        string[] locks = [Path.Combine(gitDir, "index.lock"), Path.Combine(gitDir, "HEAD.lock"), Path.Combine(run.Repo, ".git", "refs", "heads", "metaconcert", $"{run.RunId}.lock")];
        foreach (string path in locks)
            await File.WriteAllTextAsync(path, "", TestContext.Current.CancellationToken);

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains($"The change is on the branch metaconcert/{run.RunId}", done.Text, StringComparison.Ordinal);
    }

    private async Task ToTheEndAsync()
    {
        await run.AnswerAsync(answer => answer with { Go = true });
        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });
        Assert.Contains("is done", done.Text, StringComparison.Ordinal);
    }
}
