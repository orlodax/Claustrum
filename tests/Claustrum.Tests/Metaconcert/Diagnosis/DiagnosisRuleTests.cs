using Claustrum.Core.Model;
using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The readers and rules that cut an answer or decide something, one at a time.
public sealed class DiagnosisRuleTests
{
    [Fact]
    public void ARankingIsReadInItsOwnOrderWithEveryFieldWhereItWasWritten()
    {
        Hypothesis[] read = HypothesisReader.Read("mc-diagnostician", Answers.Ranking);

        Assert.Equal(["H2", "H1", "H3"], read.Select(one => one.Code));
        Assert.Equal("The sum starts from minus one instead of zero CHOSEN-LIME", read[0].Statement);
        Assert.Equal("MECHANISM-QUINCE total.sh:3 sets total=-1, as H1 would not explain.", read[0].Mechanism);
        Assert.Equal("`sh total.sh` TEST-CHERRY", read[0].Test);
        Assert.Equal("- `P`: it prints -1 - `stands`\n  - `Q`: it prints 0 - `kills`", read[0].Outcome.Trim());
        Assert.Equal("COST-PLANTAIN seconds.", read[0].Cost);
        Assert.Equal("high.", read[0].Prior);
        // The last entry ends where the ranking starts.
        Assert.Equal("low.", read[2].Prior);
    }

    [Theory]
    [InlineData("- **H1: The cache is stale**")]
    [InlineData("#### H1. The cache is stale")]
    [InlineData("**H1** - The cache is stale")]
    [InlineData("1. **H1**: The cache is stale")]
    [InlineData("H1:\nThe cache is stale")]
    public void AnEntryIsFoundHoweverItsFirstLineIsWritten(string first)
    {
        Hypothesis read = Assert.Single(HypothesisReader.Read("m", $"### HYPOTHESES\n\n{first}\n- Test: `x`\n\n### RANKING\n1. H1"));

        Assert.Equal("The cache is stale", read.Statement);
        Assert.Equal("`x`", read.Test);
    }

    [Fact]
    public void ARemarkBesideTheCodeIsNoPartOfTheClaimAndACodeBlockIsNotCut()
    {
        const string ranking = """
            ### HYPOTHESES
            - **H3 (forced, weak): The disk is full**
            - Test:
            ```bash
            echo "Prior: not a label"
            ### RANKING
            - **H4: not an entry**
            ```
            - Prior: low
            """;

        Hypothesis read = Assert.Single(HypothesisReader.Read("m", ranking));

        Assert.Equal("The disk is full", read.Statement);
        Assert.Contains("(forced, weak)", read.Prior, StringComparison.Ordinal);
        Assert.Contains("Prior: not a label", read.Test, StringComparison.Ordinal);
        Assert.Contains("H4: not an entry", read.Test, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("- `P`: it prints -1 - `stands`\n- `Q`: it prints 0 - `kills`", false)]
    [InlineData("- `P`: it prints -1 - `kills`\n- `Q`: it prints 0 - `stands`", true)]
    [InlineData("P: nothing - kills; Q: a line - stands", true)]
    [InlineData("- **P**: the server stands up and\n  the log is empty (kills)\n- **Q**: otherwise: stands.", true)]
    [InlineData("P = exit 0, this kills it\nQ = exit 1, so it stands", true)]
    public void AnOutcomeMapThatSaysWhichResultKillsIsRead(string outcome, bool pKills) => Assert.Equal(pKills, OutcomeMap.PKills(outcome));

    [Theory]
    [InlineData("- P: it prints -1 - stands\n- Q: it prints 0 - stands")]
    [InlineData("- P: it prints -1 - kills\n- Q: it prints 0 - kills")]
    [InlineData("- P: it prints -1 - stands")]
    [InlineData("- P: it prints -1\n- Q: it prints 0")]
    [InlineData("- P: a - kills\n- Q: b - stands\n- P: c - stands")]
    [InlineData("- A: it prints -1 - stands\n- B: it prints 0 - kills")]
    [InlineData("- P: the process that stands by kills the job\n- Q: it does not - stands")]
    [InlineData("")]
    public void AnOutcomeMapThatDoesNotSayItPlainlyIsNotGuessedAt(string outcome) => Assert.Null(OutcomeMap.PKills(outcome));

    [Theory]
    [InlineData("**A. Reporter's own instinct** - the pool is too small.\n**B. Prior** - none.\n**C. Disclosures** - none.", "The reporter's own guess:\nthe pool is too small.")]
    [InlineData("**A. Reporter's own instinct** - absent.\n**B. Prior third-party claims** - \"Empty lines are skipped\"\n**C. x** - none.", "Written there before:\n\"Empty lines are skipped\"")]
    [InlineData("#### A. Reporter's own instinct\nThe pool is too small.\n#### B. Prior\nNone.", "The reporter's own guess:\nThe pool is too small.")]
    [InlineData("The whole quarantine in a shape nobody asked for: the pool.", "The whole quarantine in a shape nobody asked for: the pool.")]
    public void WhatTheReportClaimsIsShownToThePerson(string quarantine, string shown) => Assert.Equal(shown, QuarantineReader.Claims(quarantine));

    [Theory]
    [InlineData("**A. Reporter's own instinct** - absent.\n**B. Prior third-party claims** - none.\n**C. Non-causal** - it was tried before.")]
    [InlineData("**A. Reporter's own instinct** — none stated.\n**B. Prior** — N/A\n**C. Non-causal** — none.")]
    [InlineData("#### A. Instinct\n- (none)\n#### B. Prior\nNo prior claims.")]
    [InlineData("none")]
    [InlineData("")]
    [InlineData(null)]
    public void AReportThatClaimsNothingClaimsNothing(string? quarantine) => Assert.Null(QuarantineReader.Claims(quarantine));

    // A causal claim may well begin with a word that also says "there is none": it is still the reporter's claim.
    [Theory]
    [InlineData("**A. Reporter's own instinct** - Nothing invalidates the cache after a write.\n**B. Prior** - none.")]
    [InlineData("**A. Reporter's own instinct** - None of the retries reset the counter, I bet.\n**B. Prior** - none.")]
    [InlineData("**A. Reporter's own instinct** - Empty cache entries are served as hits.\n**B. Prior** - none.")]
    public void AClaimThatBeginsWithNothingIsStillAClaim(string quarantine) => Assert.NotNull(QuarantineReader.Claims(quarantine));

    [Theory]
    [InlineData("I don't know")]
    [InlineData("  idk. ")]
    [InlineData("No idea, sorry")]
    [InlineData("not sure yet")]
    [InlineData("boh")]
    [InlineData("non lo so")]
    [InlineData("???")]
    [InlineData("")]
    [InlineData(null)]
    public void SayingOneDoesNotKnowIsNoSuspicion(string? answer) => Assert.False(PersonsWords.Say(answer));

    [Theory]
    [InlineData("not sure, maybe the cache")]
    [InlineData("I don't know, the loop?")]
    [InlineData("nothing is closing the handle")]
    [InlineData("no timeout on the call")]
    public void ASuspicionSaidDoubtfullyIsStillOne(string answer) => Assert.True(PersonsWords.Say(answer));

    [Theory]
    [InlineData("", "P - kills, Q - stands", "it has no test")]
    [InlineData("run it", "", "does not say what each result")]
    [InlineData("run it for H2", "P - kills\nQ - stands", "names a hypothesis")]
    [InlineData("run it (hypothesis #2)", "P - kills\nQ - stands", "names a hypothesis")]
    [InlineData("grep for it", "P - kills, as the pool is never returned to its owner\nQ - stands", "repeats a hypothesis")]
    [InlineData("run it", "P - kills\nQ - kills", "not two, P and Q")]
    public void ATestThatCannotBeRunBlindIsRefused(string test, string outcome, string why)
    {
        Hypothesis other = Of(2, "The pool is never returned to its owner", "x", "y");

        Assert.Contains(why, TestMessage.Refusal(Of(1, "The cache is stale after a write", test, outcome), [other]), StringComparison.Ordinal);
    }

    [Fact]
    public void ATestThatSaysNothingOfItsHypothesisIsSent()
    {
        Hypothesis chosen = Of(1, "The cache is stale after a write", "sh total.sh", "- P: -1 - stands\n- Q: 0 - kills");

        Assert.Null(TestMessage.Refusal(chosen, [chosen]));
    }

    [Fact]
    public void WordsShownToThePersonAreIndentedAndCutOnlyWithASaying()
    {
        Assert.Equal("    a\n\n    ### b", TextBlocks.Quoted("\na\r\n\r\n### b\n"));
        Assert.Equal("abc", TextBlocks.Capped("abc", 3, "the folder"));
        Assert.Equal("ab\n[2 more characters in the folder]", TextBlocks.Capped("abcd", 2, "the folder"));
    }

    [Theory]
    [InlineData("H2 is wrong, and so is `H2`.", "hypothesis 1 is wrong, and so is hypothesis 1.")]
    [InlineData("an H2 database, embedded H2, H2 2.1, H2 console", "an H2 database, embedded H2, H2 2.1, H2 console")]
    [InlineData("`grep H2 log` and H9", "`grep H2 log` and H9")]
    [InlineData("see H2\n```\nH2\n```", "see hypothesis 1\n```\nH2\n```")]
    public void AMembersOwnCodesBecomeTheNumbersThePersonChoosesBy(string prose, string shown)
    {
        Hypothesis[] all = [Of(1, "s", "t", "o") with { Code = "H2", Member = "m" }];

        Assert.Equal(shown, DiagnosisText.Plain(prose, "m", all));
        Assert.Equal(prose, DiagnosisText.Plain(prose, "another-member", all));
    }

    // Who was right, from the person's answer on which hypothesis is theirs and what the tests of the last ranking showed.
    [Theory]
    [InlineData(false, false, null, "", "no-comparison")]
    [InlineData(true, false, null, "", "unresolved")]
    [InlineData(true, false, 1, "1:Stood", "agreed")]
    [InlineData(false, true, null, "1:Stood", "diverged")]
    [InlineData(true, false, 2, "2:Died 1:Stood", "diverged-and-member-was-right")]
    [InlineData(true, false, 2, "1:Died 2:Stood", "diverged-and-human-was-right")]
    [InlineData(true, false, 2, "1:Inconclusive", "diverged")]
    public void TheVerdictFollowsTheFixedRules(bool hunch, bool claim, int? same, string tests, string verdict)
    {
        DiagnosisState state = new()
        {
            RankedRound = 1,
            SameAs = same,
            EarlierClaim = claim,
            Tests =
            [
                .. tests.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(test => test.Split(':'))
                    .Select(test => new TestRun(1, test[0][0] - '0', "s", Enum.Parse<TestOutcome>(test[1]))),
                // An earlier ranking's test decides nothing.
                new TestRun(0, 1, "old", TestOutcome.Stood),
            ],
        };

        Assert.Equal(verdict, DiagnosisVerdict.Of(state, hunch));
    }

    [Fact]
    public void EveryVerdictIsSaidInItsOwnSentence()
    {
        string[] verdicts = ["no-comparison", "unresolved", "agreed", "diverged", "diverged-and-member-was-right", "diverged-and-human-was-right"];

        Assert.Equal(verdicts.Length, verdicts.Select(verdict => DiagnosisVerdict.Meaning(verdict, hunch: true)).Distinct(StringComparer.Ordinal).Count());
        Assert.StartsWith("The report named another cause", DiagnosisVerdict.Meaning("diverged", hunch: false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RunStatus.Cancelled, "x", "cancelled")]
    [InlineData(RunStatus.Timeout, "x", "timed out")]
    [InlineData(RunStatus.Failed, "  API Error: 529 overloaded\nand a second line", "API Error: 529 overloaded")]
    [InlineData(RunStatus.Failed, /*lang=json,strict*/ "{\"type\":\"system\",\"secret\":1}", "otherwise")]
    [InlineData(RunStatus.Failed, null, "otherwise")]
    public void AFailureIsOneLineAndNeverAStream(RunStatus status, string? error, string reason)
    {
        MemberReceipt receipt = new("m", "sonnet", status, [], [], [], [], [], 0, [], 1, null);

        Assert.Equal(reason, FailureReason.Of(new MemberAnswer(receipt, "", error, []), "otherwise"));
        Assert.Equal(300, FailureReason.Of(new MemberAnswer(receipt with { Status = RunStatus.Failed }, "", new string('a', 900), []), "otherwise").Length);
    }

    // What the person is shown of a held piece that is about to be sent: the sent text's own words, and all of them.
    [Fact]
    public void TheCopiedPassagesAreTheOnesTheCheckCounts()
    {
        const string held = "I think the seed value was typed wrong yesterday evening.\nThe cache is very old.";
        const string sent = "Run it. THE SEED VALUE WAS TYPED WRONG, yesterday evening! Then note that the cache is very old; stop.";

        Assert.Equal(["THE SEED VALUE WAS TYPED WRONG, yesterday evening", "the cache is very old"], CopyCheck.Passages(held, sent));
        Assert.Empty(CopyCheck.Passages(held, "Run it and look at the cache."));
    }

    // Each pause takes its own verbs and no other; an answer outside them is refused, never guessed at.
    [Theory]
    [InlineData(nameof(PauseKind.Start), "--go --stop")]
    [InlineData(nameof(PauseKind.HeldPassage), "--go --stop")]
    [InlineData(nameof(PauseKind.Choose), "--test --stop")]
    [InlineData(nameof(PauseKind.TestFailed), "--go --choose-again --stop")]
    [InlineData(nameof(PauseKind.Inconclusive), "--go --choose-again --stop")]
    [InlineData(nameof(PauseKind.Questions), "--go --stop")]
    [InlineData(nameof(PauseKind.MapWrong), "--go --stop")]
    [InlineData(nameof(PauseKind.MapUnclear), "--go --map-again --stop")]
    public void EachPauseTakesItsOwnAnswers(string pause, string taken)
    {
        DiagnosisState state = new() { Pause = new DiagnosisPause(1, Enum.Parse<PauseKind>(pause)), Hypotheses = [Of(1, "s", "t", "o")] };
        DiagnosisRoster nobody = new("here", [], []);
        DiagnosisAnswer none = new("p1");
        (string Verb, DiagnosisAnswer Answer)[] verbs =
        [
            ("--go", none with { Go = true }), ("--stop", none with { Stop = true }), ("--test", none with { Test = "1" }),
            ("--another-test", none with { AnotherTest = true }), ("--choose-again", none with { ChooseAgain = true }), ("--map-again", none with { MapAgain = true }),
        ];

        Assert.All(verbs, verb => Assert.Equal(taken.Split(' ').Contains(verb.Verb), AnswerRules.Refusal(state, nobody, hunch: false, verb.Answer) is null));
    }

    // No words are added to a member's prompt: another test is asked only of an author whose own file takes `test-wanted`.
    [Fact]
    public void AnotherTestIsOfferedOnlyWhereItsAuthorTakesTheQuestion()
    {
        DiagnosisMember author = new(TestMember("symptom-brief"), "here");
        DiagnosisMember tester = new(TestMember("pre-registered-test") with { Name = "mc-runs", Phase = "falsify" }, "here");
        DiagnosisState state = new() { Hypotheses = [Of(1, "s", "t", "o") with { Member = "mc-test" }], Chosen = 1 };

        Assert.Equal("no member of this run runs tests", AnswerRules.WhyNoOtherTest(state, new("here", [author], [])));
        Assert.Contains("does not take `test-wanted`", AnswerRules.WhyNoOtherTest(state, new("here", [author, tester], [])), StringComparison.Ordinal);
        Assert.True(AnswerRules.CanAskForAnotherTest(state, new("here", [new(TestMember("symptom-brief, test-wanted"), "here"), tester], [])));
    }

    private static MemberFile TestMember(string receives) => TestMembers.Parse(receives: receives);

    private static Hypothesis Of(int number, string statement, string test, string outcome) => new(number, $"H{number}", "m", statement, "", "", test, outcome, "", "");
}
