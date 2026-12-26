using System.Diagnostics;
using System.Globalization;
using Claustrum.Core.Model;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// Answers that are refused or come twice, and a run taken up again by another process. A process that is killed is DiagnosisCliTests'.
public sealed class DiagnosisResumeTests : IDisposable
{
    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    [Fact]
    public async Task ARefusedAnswerLeavesTheQuestionOpenAsync()
    {
        await run.StartAsync();
        await RefusedAsync(answer => answer with { Test = "1" }, "takes exactly one of --go, --stop");
        await RefusedAsync(answer => answer with { Go = true, Answers = "x" }, "--answers answers the open questions only");
        await run.AnswerAsync(answer => answer with { Go = true, Hunch = "HUNCH-MANGO it is the loop" });
        string state = await File.ReadAllTextAsync(Path.Combine(run.RunPath, "state.json"), TestContext.Current.CancellationToken);
        int started = run.Crew.Asked.Count;

        await RefusedAsync(answer => answer, "takes exactly one of --test, --stop");
        await RefusedAsync(answer => answer with { Go = true }, "takes exactly one of");
        await RefusedAsync(answer => answer with { Test = "1", Stop = true }, "takes exactly one of");
        await RefusedAsync(answer => answer with { Test = "" }, "--test takes one of 1, 2, 3, or none");
        await RefusedAsync(answer => answer with { Test = "4", SameAs = "none" }, "--test takes one of");
        await RefusedAsync(answer => answer with { Test = "1" }, "--same-as <number|none>");
        await RefusedAsync(answer => answer with { Test = "1", SameAs = "" }, "--same-as takes a number from 1 to 3");
        await RefusedAsync(answer => answer with { Test = "1", SameAs = "9" }, "--same-as takes a number from 1 to 3");
        await RefusedAsync(answer => answer with { Stop = true, SameAs = "1" }, "--same-as goes with --test");
        await RefusedAsync(answer => answer with { Test = "1", SameAs = "1", Hunch = "late" }, "--hunch and --estimate answer the start of a run only");
        await RefusedAsync(answer => answer with { Pause = "p1", Go = true }, "is not the one the run waits on, which is p2");
        await RefusedAsync(answer => answer with { Pause = "", Test = "1" }, "is not the one the run waits on");

        Assert.Equal(state, await File.ReadAllTextAsync(Path.Combine(run.RunPath, "state.json"), TestContext.Current.CancellationToken));
        Assert.Equal(["p1.json"], Directory.EnumerateFiles(Path.Combine(run.RunPath, "answers")).Select(path => Path.GetFileName(path)));
        Assert.Equal(started, run.Crew.Asked.Count);
    }

    [Fact]
    public async Task AnAnswerIsTakenOnceAsync()
    {
        await run.ToTheChoiceAsync();
        DiagnosisAnswer first = new(run.Pause) { Stop = true };
        await run.AnswerAsync(_ => first);

        MetaconcertException again = await Assert.ThrowsAsync<MetaconcertException>(() =>
            run.NewPath().AnswerAsync(run.RunId, first, null, TestContext.Current.CancellationToken));

        Assert.Contains("was answered already, and the run is over", again.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("20990101-000000-00000000")]
    [InlineData("..")]
    [InlineData("../..")]
    [InlineData("")]
    public async Task ARunThatIsNotThereIsSaidSoAndNothingIsTouchedAsync(string id)
    {
        await run.StartAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        DiagnosisPath path = run.NewPath();

        Assert.All(
            [
                await Assert.ThrowsAsync<MetaconcertException>(() => path.AnswerAsync(id, new DiagnosisAnswer("p1") { Go = true }, null, token)),
                await Assert.ThrowsAsync<MetaconcertException>(() => path.ContinueAsync(id, null, token)),
                await Assert.ThrowsAsync<MetaconcertException>(() => path.ForgetAsync(id, discardChange: true, token)),
                Assert.Throws<MetaconcertException>(() => path.Show(id)),
            ],
            refused => Assert.Contains($"no such run: {id}", refused.Message, StringComparison.Ordinal));
        Assert.True(Directory.Exists(run.RunPath));
    }

    // While one process works, a second answer, a `continue` and a `forget` are all turned away and start nobody.
    [Fact]
    public async Task WhileARunIsWorkedOnNobodyElseMovesItAsync()
    {
        await run.ToTheChoiceAsync();
        using ManualResetEventSlim testing = new();
        using ManualResetEventSlim release = new();
        run.Crew.BeforeAnswering = member =>
        {
            if (member == "mc-falsify")
            {
                testing.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)), "never released");
            }
        };
        CancellationToken token = TestContext.Current.CancellationToken;
        DiagnosisAnswer answer = new(run.Pause) { Test = "1", SameAs = "2" };
        Task<DiagnosisOutcome> first = Task.Run(() => run.NewPath().AnswerAsync(run.RunId, answer, null, token), token);
        Assert.True(testing.Wait(TimeSpan.FromSeconds(30), token), "the test never started");

        DiagnosisPath second = run.NewPath();
        try
        {
            Assert.All(
                [
                    await Assert.ThrowsAsync<MetaconcertException>(() => second.AnswerAsync(run.RunId, answer with { Test = "2" }, null, token)),
                    await Assert.ThrowsAsync<MetaconcertException>(() => second.ContinueAsync(run.RunId, null, token)),
                    await Assert.ThrowsAsync<MetaconcertException>(() => second.ForgetAsync(run.RunId, discardChange: true, token)),
                ],
                refused => Assert.Contains("another claustrum is working on run", refused.Message, StringComparison.Ordinal));
            Assert.Contains("It is at the Test step, running or interrupted.", second.Show(run.RunId).Text, StringComparison.Ordinal);
        }
        finally
        {
            release.Set();
        }

        Assert.True((await first).Waiting);
        Assert.Equal(1, run.Crew.Times("mc-falsify"));
    }

    [Fact]
    public async Task OfTwoAnswersGivenAtOnceOneIsTakenAsync()
    {
        await run.ToTheChoiceAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        using Barrier together = new(2);

        Task<bool>[] answers =
        [
            .. Enumerable.Range(1, 2).Select(number => number.ToString(CultureInfo.InvariantCulture)).Select(test => Task.Run(
                async () =>
                {
                    DiagnosisPath path = run.NewPath();
                    together.SignalAndWait(token);
                    try
                    {
                        await path.AnswerAsync(run.RunId, new DiagnosisAnswer(run.Pause) { Test = test, SameAs = "none" }, null, token);
                        return true;
                    }
                    catch (MetaconcertException)
                    {
                        return false;
                    }
                },
                token)),
        ];

        Assert.Single(await Task.WhenAll(answers), taken => taken);
        Assert.Equal(1, run.Crew.Times("mc-falsify"));
    }

    [Fact]
    public async Task AfterAMemberFailsContinueRunsOnlyWhatDidNotFinishAsync()
    {
        run.Crew.Answers["mc-cartographer"] = [null, Answers.Map];
        await run.StartAsync();

        DiagnosisOutcome failed = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.False(failed.Waiting);
        Assert.Equal(RunStatus.Failed, failed.Status);
        Assert.Contains("could not go past the Map step: mc-cartographer:", failed.Text, StringComparison.Ordinal);
        Assert.Contains($"claustrum metaconcert continue {run.RunId}", failed.Text, StringComparison.Ordinal);
        Assert.Contains("It stopped at the Map step", run.NewPath().Show(run.RunId).Text, StringComparison.Ordinal);

        run.AssertWaitsOn(PauseKind.Choose, await run.ContinueAsync());
        Assert.Equal(1, run.Crew.Times("mc-observer"));
        Assert.Equal(1, run.Crew.Times("mc-signature"));
        Assert.Equal(2, run.Crew.Times("mc-cartographer"));
        Assert.Null(run.State().Failure);
    }

    // A member whose piece the run can do without fails: the run goes on and says so.
    [Fact]
    public async Task AMemberTheRunCanDoWithoutFailsAndItIsADefectAsync()
    {
        run.Crew.Answers["mc-signature"] = [null];

        DiagnosisOutcome choice = await run.ToTheChoiceAsync();

        Assert.Contains("There is no forecast", choice.Text, StringComparison.Ordinal);
        Assert.Contains(run.State().Defects, defect => defect.StartsWith("failed: mc-signature:", StringComparison.Ordinal));
    }

    // One that had answered when the cancel came is kept; one that was stopped is asked again.
    [Theory]
    [InlineData("mc-observer", true, 1)]
    [InlineData("mc-observer", false, 2)]
    [InlineData("mc-adversary", true, 1)]
    [InlineData("mc-adversary", false, 2)]
    public async Task ACancelKeepsWhatWasPaidForAndContinueRunsTheRestAsync(string cancelled, bool answered, int asked)
    {
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Action<string> does = run.Crew.Does.GetValueOrDefault(cancelled) ?? (_ => { });
        if (answered)
            run.Crew.BeforeAnswering = member =>
            {
                if (member == cancelled)
                    cancel.Cancel();
            };
        else
            run.Crew.Does[cancelled] = _ => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await run.StartAsync();
            await run.AnswerAsync(answer => answer with { Go = true }, cancel.Token);
            await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" }, cancel.Token);
            await run.AnswerAsync(answer => answer with { Go = true }, cancel.Token);
        });
        run.Crew.BeforeAnswering = null;
        run.Crew.Does[cancelled] = does;
        int builders = run.Crew.Times("mc-builder");

        DiagnosisOutcome on = await run.ContinueAsync();

        Assert.Equal(asked, run.Crew.Times(cancelled));
        if (cancelled == "mc-observer")
        {
            run.AssertWaitsOn(PauseKind.Choose, on);
            return;
        }

        Assert.Contains("is done", on.Text, StringComparison.Ordinal);
        Assert.Equal(builders, run.Crew.Times("mc-builder"));
        Assert.Equal(1, TestGit.CommitCount(run.Repo, $"{run.Base}..metaconcert/{run.RunId}"));
    }

    // The process that took the answer died before it saved what the answer led to.
    [Fact]
    public async Task ContinueAppliesAnAnswerThatWasTakenAndNotActedOnAsync()
    {
        await run.StartAsync();
        Assert.True(run.Store.Claim(new DiagnosisAnswer("p1") { Go = true, Hunch = "HUNCH-MANGO it is the loop" }));
        await Assert.ThrowsAsync<MetaconcertException>(() => run.AnswerAsync(answer => answer with { Stop = true }));

        DiagnosisOutcome choice = await run.ContinueAsync();

        run.AssertWaitsOn(PauseKind.Choose, choice);
        Assert.Contains("HUNCH-MANGO", choice.Text, StringComparison.Ordinal);
        int started = run.Crew.Asked.Count;
        Assert.Equal(choice.Text, (await run.ContinueAsync()).Text);
        Assert.Equal(started, run.Crew.Asked.Count);
    }

    [Fact]
    public async Task ALedgerThatCannotBeWrittenIsTriedAgainAndWrittenOnceAsync()
    {
        await run.ToTheChoiceAsync();
        run.Write(".metaconcert", "a file where the folder goes\n");

        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Stop = true });

        Assert.Contains($"Not written to {run.Ledger}:", over.Text, StringComparison.Ordinal);
        File.Delete(Path.Combine(run.Repo, ".metaconcert"));
        DiagnosisOutcome again = await run.ContinueAsync();
        Assert.Contains($"Written to {run.Ledger}", again.Text, StringComparison.Ordinal);
        await run.ContinueAsync();
        Assert.Single((await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken)).Split('\n'), line => line.EndsWith(run.RunId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACopyThatIsGoneWithAnUncommittedChangeIsBuiltAgainAsync()
    {
        run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("HELD", "Perhaps.", StringComparison.Ordinal), Answers.Built];
        await run.ToTheQuestionsAsync();
        await run.AnswerAsync(answer => answer with { Go = true });
        TempTree.Delete(run.Copy);

        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("is done", done.Text, StringComparison.Ordinal);
        Assert.Contains("the copy holding the change is gone: building again", run.Progress);
        Assert.Equal(2, run.Crew.Times("mc-builder"));
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"metaconcert/{run.RunId}:total.sh"));
    }

    // Only a process that is certainly the recorded one is stopped: a pid used again belongs to somebody else.
    [Theory]
    [InlineData(0, true)]
    [InlineData(-3600, false)]
    [InlineData(3600, false)]
    public async Task OnlyTheRecordedProcessIsStoppedAsync(int startedOffsetSeconds, bool stopped)
    {
        FakeClaude.RequirePosixShell();
        CancellationToken token = TestContext.Current.CancellationToken;
        RunFolder folder = RunFolder.Create(run.Platform);
        using Process sleeper = Process.Start("sleep", "60");
        try
        {
            folder.Started(new MemberProcess("01-mc-builder", "mc-builder", sleeper.Id, sleeper.StartTime.ToUniversalTime().AddSeconds(startedOffsetSeconds)));
            List<string> said = [];

            OrphanedMembers.Stop(folder, said.Add);

            Assert.Equal(stopped, sleeper.HasExited);
            Assert.Equal(stopped ? 1 : 0, said.Count);
            Assert.Empty(folder.Processes());
        }
        finally
        {
            sleeper.Kill();
            await sleeper.WaitForExitAsync(token);
        }
    }

    [Fact]
    public async Task AMemberThatFinishedIsNotLeftOnRecordAsync()
    {
        await run.ToTheChoiceAsync();

        Assert.Empty(run.Folder.Processes());
    }

    private async Task RefusedAsync(Func<DiagnosisAnswer, DiagnosisAnswer> says, string why)
    {
        MetaconcertException refused = await Assert.ThrowsAsync<MetaconcertException>(() => run.AnswerAsync(says));
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }
}
