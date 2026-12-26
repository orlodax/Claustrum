using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// What happens around the test of a chosen hypothesis, and around a builder that finds the map wrong.
public sealed class DiagnosisTestStepTests : IDisposable
{
    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    [Fact]
    public async Task ADeadHypothesisLeavesTheListAndItsEvidenceStaysWithItAsync()
    {
        run.Crew.Answers["mc-falsify"] = [Answers.Observed("Q"), Answers.Observed("P")];
        await run.ToTheChoiceAsync();

        DiagnosisOutcome again = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });

        run.AssertWaitsOn(PauseKind.Choose, again);
        Assert.Contains("The test ruled this one out: The sum starts from minus one", again.Text, StringComparison.Ordinal);
        Assert.Contains("OBSERVED-MEDLAR branch Q", again.Text, StringComparison.Ordinal);
        Assert.Contains("Ruled out by a test:\n  1. The sum starts from minus one", again.Text, StringComparison.Ordinal);
        Assert.Contains("--test <2|3|none>\n", again.Text, StringComparison.Ordinal);
        await Assert.ThrowsAsync<MetaconcertException>(() => run.AnswerAsync(answer => answer with { Test = "1" }));

        DiagnosisOutcome questions = await run.AnswerAsync(answer => answer with { Test = "2" });

        run.AssertWaitsOn(PauseKind.Questions, questions);
        Assert.Contains("The hypothesis: The loop stops one item early", questions.Text, StringComparison.Ordinal);
        Assert.Contains("Evidence for it: a test ran and left it standing.", questions.Text, StringComparison.Ordinal);
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });
        // The person's was the second of the ranking: it stood, and the member's first died.
        Assert.Contains("Who was right: diverged-and-human-was-right", done.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("### BRANCH MATCHED\nmaybe the first\n")]
    [InlineData("### BRANCH MATCHED\nNOT-RUN\nthe command is not installed\n")]
    [InlineData("### BRANCH MATCHED\nP\n\n### RAW OBSERVATION\nx\n\n### BRANCH MATCHED\nQ\n")]
    [InlineData("### RAW OBSERVATION\nit printed -1, so P\n")]
    public async Task AnAnswerThatIsNeitherOutcomeIsATestNobodyRanAsync(string observation)
    {
        run.Crew.Answers["mc-falsify"] = [observation];
        await run.ToTheChoiceAsync();

        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });

        run.AssertWaitsOn(PauseKind.TestFailed, asked);
        Assert.Contains("there is no result of the test", asked.Text, StringComparison.Ordinal);
        Assert.Empty(run.State().Tests);
        DiagnosisOutcome questions = await run.AnswerAsync(answer => answer with { Go = true });
        Assert.Contains("Evidence for it: none, no test of it ran.", questions.Text, StringComparison.Ordinal);
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });
        Assert.Contains("Who was right: unresolved", done.Text, StringComparison.Ordinal);
        Assert.Contains("built without a test that left the hypothesis standing", done.Text, StringComparison.Ordinal);
    }

    // A test counts only when it ran as written and the answer names one branch and nothing else on that line.
    [Theory]
    [InlineData("ran it with bash in place of sh", "P")]
    [InlineData("added `set -x` to see the loop", "Q")]
    [InlineData("none, except that the path was changed", "NONE")]
    [InlineData("none", "P or Q")]
    [InlineData("none", "P (in part)")]
    [InlineData("none", "Q - though a second run printed otherwise")]
    public async Task ATestThatDidNotRunAsWrittenIsATestNobodyRanAsync(string deviations, string branch)
    {
        run.Crew.Answers["mc-falsify"] = [$"### DEVIATIONS\n{deviations}\n\n### RAW OBSERVATION\nx\n\n### BRANCH MATCHED\n{branch}\nbecause\n"];
        await run.ToTheChoiceAsync();

        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });

        run.AssertWaitsOn(PauseKind.TestFailed, asked);
        Assert.Empty(run.State().Tests);
        await run.AnswerAsync(answer => answer with { Go = true });
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });
        Assert.Contains("Who was right: unresolved", done.Text, StringComparison.Ordinal);
    }

    // Seen live 2026-12-26: a member that only timed the command says so in a sentence, and only a person can tell that from a changed test.
    [Theory]
    [InlineData("P")]
    [InlineData("Q")]
    [InlineData("NONE")]
    public async Task ATestOnlyWrappedCountsWhenThePersonSaysSoAsync(string branch)
    {
        (TestOutcome outcome, PauseKind next) = branch switch
        {
            "P" => (TestOutcome.Stood, PauseKind.Questions),
            "Q" => (TestOutcome.Died, PauseKind.Choose),
            _ => (TestOutcome.Inconclusive, PauseKind.Inconclusive),
        };
        run.Crew.Answers["mc-falsify"] = [$"### DEVIATIONS\nNone to the command, prefixed with `time`.\n\n### BRANCH MATCHED\n{branch}\nbecause\n"];
        await run.ToTheChoiceAsync();
        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        run.AssertWaitsOn(PauseKind.TestFailed, asked);
        Assert.Contains("--as-written", asked.Text, StringComparison.Ordinal);
        Assert.Contains($"then the hypothesis {DiagnosisText.Said(outcome)}", asked.Text, StringComparison.Ordinal);

        DiagnosisOutcome after = await run.AnswerAsync(answer => answer with { AsWritten = true });

        run.AssertWaitsOn(next, after);
        Assert.Equal(outcome, run.State().Tests.Single().Outcome);
        Assert.Null(run.State().Doubted);
        Assert.Contains(run.State().Defects, defect => defect.Contains("with its result in view", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("### DEVIATIONS\nnone\n\n### BRANCH MATCHED\nP or Q\n")]
    [InlineData("### DEVIATIONS\nran it with bash\n\n### BRANCH MATCHED\nNOT-RUN\nno shell\n")]
    public async Task WithoutAPlainAnswerThereIsNoResultToCountAsync(string observation)
    {
        run.Crew.Answers["mc-falsify"] = [observation];
        await run.ToTheChoiceAsync();
        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        Assert.DoesNotContain("--as-written", asked.Text, StringComparison.Ordinal);

        MetaconcertException refused = await Assert.ThrowsAsync<MetaconcertException>(() => run.AnswerAsync(answer => answer with { AsWritten = true }));

        Assert.Contains("takes exactly one of", refused.Message, StringComparison.Ordinal);
        Assert.Empty(run.State().Tests);
    }

    [Theory]
    [InlineData("None.", "P.")]
    [InlineData("**none**", "`P`")]
    // Bold, a line of one word is read as the next heading and the section comes out empty.
    [InlineData("none", "**P**")]
    public async Task ATestRunAsWrittenCountsHoweverItsWordsAreDressedAsync(string deviations, string branch)
    {
        run.Crew.Answers["mc-falsify"] = [$"### DEVIATIONS\n{deviations}\n\n### BRANCH MATCHED\n{branch}\nbecause\n"];
        await run.ToTheChoiceAsync();

        DiagnosisOutcome questions = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });

        run.AssertWaitsOn(PauseKind.Questions, questions);
        Assert.Equal(TestOutcome.Stood, run.State().Tests.Single().Outcome);
    }

    [Theory]
    [InlineData("**H2: The sum starts from minus one\ninstead of zero SECOND-LINE**")]
    [InlineData("H2:\nThe sum starts from minus one\ninstead of zero SECOND-LINE")]
    public async Task AStatementOfSeveralLinesReachesThePersonAndTheBuilderWholeAsync(string entry)
    {
        run.Crew.Answers["mc-diagnostician"] =
            [Answers.Ranking.Replace("**H2: The sum starts from minus one instead of zero CHOSEN-LIME**", entry, StringComparison.Ordinal)];

        DiagnosisOutcome choice = await run.ToTheChoiceAsync();
        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
        await run.AnswerAsync(answer => answer with { Go = true });

        string builder = run.Crew.Briefs("mc-builder").Single();
        Assert.All(["The sum starts from minus one", "instead of zero SECOND-LINE"], half =>
        {
            Assert.Contains(half, choice.Text, StringComparison.Ordinal);
            Assert.Contains(half, builder, StringComparison.Ordinal);
        });
    }

    // Git lists no ignored file, so the copy looks untouched: the report has to say otherwise.
    [Fact]
    public async Task AChangeOnlyInAnIgnoredFileIsNamedAndNotCalledNoChangeAsync()
    {
        run.Write(".gitignore", "*.local\n");
        TestGit.CommitAll(run.Repo, "ignore local settings");
        run.Crew.Does["mc-builder"] = cwd => File.WriteAllText(Path.Combine(cwd, "settings.local"), "seed=0\n");
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.False(over.Waiting, over.Text);
        Assert.Contains("settings.local", over.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("changed nothing", over.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("No change was made", over.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TEST-CHERRY", "TEST-CHERRY # checks H2", "the test names a hypothesis")]
    [InlineData("TEST-CHERRY", "# The loop stops one item early REJECTED-PLUM", "the test repeats a hypothesis word for word")]
    [InlineData("`P`: it prints -1 - `stands`", "`P`: it prints -1", "its results are not two, P and Q")]
    public async Task ATestThatCannotBeSentNeverReachesTheMemberThatRunsItAsync(string from, string to, string why)
    {
        run.Crew.Answers["mc-diagnostician"] = [Answers.Ranking.Replace(from, to, StringComparison.Ordinal)];
        await run.ToTheChoiceAsync();

        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });

        run.AssertWaitsOn(PauseKind.TestFailed, asked);
        Assert.Contains(why, asked.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-falsify"));
    }

    [Fact]
    public async Task AnotherTestIsAskedOfTheAuthorAndRunInPlaceOfTheFirstAsync()
    {
        run.Crew.Answers["mc-falsify"] = [Answers.Observed("NOT-RUN"), Answers.Observed("P")];
        run.Crew.Answers["mc-diagnostician"] = [Answers.Ranking, "I cannot think of one.", Answers.Replacement];
        await run.ToTheChoiceAsync();
        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        Assert.Contains("--another-test", asked.Text, StringComparison.Ordinal);

        DiagnosisOutcome none = await run.AnswerAsync(answer => answer with { AnotherTest = true });

        run.AssertWaitsOn(PauseKind.TestFailed, none);
        Assert.Contains("the replacement has no Test and Outcome map", none.Text, StringComparison.Ordinal);

        DiagnosisOutcome questions = await run.AnswerAsync(answer => answer with { AnotherTest = true });

        run.AssertWaitsOn(PauseKind.Questions, questions);
        string wanted = run.Crew.Briefs("mc-diagnostician")[^1];
        Assert.Contains("<test-wanted>", wanted, StringComparison.Ordinal);
        Assert.Contains("CHOSEN-LIME", wanted, StringComparison.Ordinal);
        Assert.DoesNotContain("HUNCH-MANGO", wanted, StringComparison.Ordinal);
        string second = run.Crew.Briefs("mc-falsify")[^1];
        Assert.Contains("REPLACED-NECTARINE", second, StringComparison.Ordinal);
        Assert.DoesNotContain("TEST-CHERRY", second, StringComparison.Ordinal);
        Assert.Null(run.Folder.Pieces.Find("test-wanted"));
    }

    [Fact]
    public async Task ATestThatDoesNotSayCanBeLeftForAnotherChoiceAsync()
    {
        run.Crew.Answers["mc-falsify"] = [Answers.Observed("NONE"), Answers.Observed("Q")];
        await run.ToTheChoiceAsync();
        DiagnosisOutcome asked = await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        run.AssertWaitsOn(PauseKind.Inconclusive, asked);

        DiagnosisOutcome list = await run.AnswerAsync(answer => answer with { ChooseAgain = true });

        run.AssertWaitsOn(PauseKind.Choose, list);
        Assert.Contains("--test <1|2|3|none>\n", list.Text, StringComparison.Ordinal);
        Assert.Equal(TestOutcome.Inconclusive, run.State().Tests.Single().Outcome);
    }

    [Fact]
    public async Task WhenEveryHypothesisDiedOnlyNoneIsLeftAsync()
    {
        run.Crew.Answers["mc-falsify"] = [Answers.Observed("Q")];
        await run.ToTheChoiceAsync();
        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
        await run.AnswerAsync(answer => answer with { Test = "2" });
        DiagnosisOutcome empty = await run.AnswerAsync(answer => answer with { Test = "3" });

        Assert.Contains("No hypothesis is left: a test has ruled out every one.", empty.Text, StringComparison.Ordinal);
        Assert.Contains("--test <none>\n", empty.Text, StringComparison.Ordinal);
        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Test = "none" });
        Assert.Contains("you chose no hypothesis to test", over.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARankingThatNamesAHypothesisWithNoEntrySaysSoAsync()
    {
        run.Crew.Answers["mc-diagnostician"] = [Answers.Ranking.Replace("3. H3", "3. H3\n4. H4", StringComparison.Ordinal)];

        DiagnosisOutcome choice = await run.ToTheChoiceAsync();

        Assert.Contains("Not among them, since they could not be read:\n  mc-diagnostician ranks H4, for which no entry could be read", choice.Text, StringComparison.Ordinal);
        Assert.Contains("mc-diagnostician ranks H4, for which no entry could be read", run.State().Defects);
    }

    [Fact]
    public async Task AMapTheBuilderFoundWrongIsDrawnAgainAndItsChangeGoesAsync()
    {
        run.Crew.Answers["mc-builder"] = [Answers.MapWrong, Answers.Built];
        int builds = 0;
        run.Crew.Does["mc-builder"] = cwd => File.WriteAllText(Path.Combine(cwd, ++builds == 1 ? "half.txt" : "total.sh"), Answers.Fixed);
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome wrong = await run.AnswerAsync(answer => answer with { Go = true });

        run.AssertWaitsOn(PauseKind.MapWrong, wrong);
        Assert.Contains("MAPWRONG-ENDIVE", wrong.Text, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(run.Copy, "half.txt")));
        Assert.DoesNotContain(TestGit.Branches(run.Repo), branch => branch.StartsWith("metaconcert", StringComparison.Ordinal));

        DiagnosisOutcome choice = await run.AnswerAsync(answer => answer with { Go = true });

        run.AssertWaitsOn(PauseKind.Choose, choice);
        Assert.False(File.Exists(Path.Combine(run.Copy, "half.txt")));
        Assert.Equal(2, run.Crew.Times("mc-cartographer"));
        Assert.Contains("MAPWRONG-ENDIVE", run.Crew.Briefs("mc-cartographer")[1], StringComparison.Ordinal);
        Assert.Equal(1, run.Crew.Times("mc-signature"));
        Assert.Equal(1, run.Crew.Times("mc-historian"));
        Assert.Equal(2, run.Crew.Times("mc-diagnostician"));
        // A new ranking: which one is the person's is asked again.
        Assert.Contains("--same-as <1-3|none>", choice.Text, StringComparison.Ordinal);

        await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
        DiagnosisOutcome done = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("is done", done.Text, StringComparison.Ordinal);
        Assert.Equal("total.sh", TestGit.Run(run.Repo, "diff", "--name-only", run.Base, $"metaconcert/{run.RunId}"));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task ABuilderThatDoesNotSayWhetherTheMapHeldIsAskedAboutAsync(bool mapAgain, int builders)
    {
        run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("HELD", "Perhaps.", StringComparison.Ordinal), Answers.Built];
        await run.ToTheQuestionsAsync();
        DiagnosisOutcome unclear = await run.AnswerAsync(answer => answer with { Go = true });
        run.AssertWaitsOn(PauseKind.MapUnclear, unclear);

        DiagnosisOutcome next = await run.AnswerAsync(answer => mapAgain ? answer with { MapAgain = true } : answer with { Go = true });

        if (mapAgain)
        {
            run.AssertWaitsOn(PauseKind.Choose, next);
            Assert.Equal(Answers.Broken, await File.ReadAllTextAsync(Path.Combine(run.Copy, "total.sh"), TestContext.Current.CancellationToken));
            await run.AnswerAsync(answer => answer with { Test = "1", SameAs = "none" });
            next = await run.AnswerAsync(answer => answer with { Go = true });
        }

        Assert.Contains("is done", next.Text, StringComparison.Ordinal);
        Assert.Equal(builders, run.Crew.Times("mc-builder"));
        Assert.Equal(1, run.Crew.Times("mc-adversary"));
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(run.Repo, "show", $"metaconcert/{run.RunId}:total.sh"));
    }

    [Theory]
    [InlineData("**HELD**", nameof(PauseKind.Questions))]
    [InlineData("**WRONG**", nameof(PauseKind.MapWrong))]
    public async Task ABuildersBoldVerdictOnTheMapIsHeardAsync(string verdict, string expected)
    {
        run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("HELD", verdict, StringComparison.Ordinal)];
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome next = await run.AnswerAsync(answer => answer with { Go = true });

        if (expected == nameof(PauseKind.MapWrong))
            run.AssertWaitsOn(PauseKind.MapWrong, next);
        else
            Assert.Contains("is done", next.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuilderThatChangedNothingEndsTheRunWithNoBranchAsync()
    {
        run.Crew.Does.TryRemove("mc-builder", out _);
        await run.ToTheQuestionsAsync();

        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Go = true });

        Assert.Contains("is over: the builder changed nothing.", over.Text, StringComparison.Ordinal);
        Assert.Equal(0, run.Crew.Times("mc-adversary"));
        Assert.DoesNotContain(TestGit.Branches(run.Repo), branch => branch.StartsWith("metaconcert", StringComparison.Ordinal));
    }
}
