namespace Claustrum.Metaconcert;

// What each pause takes, and what each answer does to the run. An answer that is not one of these is refused and leaves the pause
// unanswered, so nothing here is ever a guess at what somebody meant.
internal static class AnswerRules
{
    private const string None = "none";

    public static string? Refusal(DiagnosisState state, DiagnosisRoster roster, bool hunch, DiagnosisAnswer answer)
    {
        PauseKind kind = state.Pause!.Kind;
        string[] takes = Verbs(state, roster);
        string[] given =
        [
            .. new (string Verb, bool Given)[]
            {
                ("--go", answer.Go), ("--stop", answer.Stop), ("--test", answer.Test is not null), ("--as-written", answer.AsWritten),
                ("--another-test", answer.AnotherTest), ("--choose-again", answer.ChooseAgain), ("--map-again", answer.MapAgain),
            }.Where(verb => verb.Given).Select(verb => verb.Verb),
        ];
        if (given is not [string verb] || !takes.Contains(verb))
            return $"pause {answer.Pause} takes exactly one of {string.Join(", ", takes)}";

        if ((answer.Hunch is not null || answer.Estimate is not null) && !(kind == PauseKind.Start && answer.Go))
            return "--hunch and --estimate answer the start of a run only, with --go";
        if (answer.Answers is not null && !(kind == PauseKind.Questions && answer.Go))
            return "--answers answers the open questions only, with --go";

        return kind == PauseKind.Choose ? RefusedChoice(state, hunch, answer)
            : answer.SameAs is not null ? "--same-as goes with --test"
            : null;
    }

    private static string[] Verbs(DiagnosisState state, DiagnosisRoster roster)
    {
        return state.Pause!.Kind switch
        {
            PauseKind.Choose => ["--test", "--stop"],
            PauseKind.TestFailed or PauseKind.Inconclusive => WithoutResult(state, roster),
            PauseKind.MapUnclear => ["--go", "--map-again", "--stop"],
            _ => ["--go", "--stop"],
        };
    }

    /// <summary>What a question about a test without a result takes, in the order it is shown.</summary>
    public static string[] WithoutResult(DiagnosisState state, DiagnosisRoster roster)
    {
        string[] asWritten = state.Doubted is null ? [] : ["--as-written"];
        string[] another = CanAskForAnotherTest(state, roster) ? ["--another-test"] : [];
        return [.. asWritten, "--go", .. another, "--choose-again", "--stop"];
    }

    public static bool CanAskForAnotherTest(DiagnosisState state, DiagnosisRoster roster) => WhyNoOtherTest(state, roster) is null;

    /// <summary>
    /// Why no other test can be asked for, or null when one can. Its author must take <c>test-wanted</c> in its own file: the program
    /// adds no words to a member's prompt.
    /// </summary>
    public static string? WhyNoOtherTest(DiagnosisState state, DiagnosisRoster roster)
    {
        if (roster.In("falsify").Length == 0)
            return "no member of this run runs tests";
        if (state.Chosen is null || roster.Find(DiagnosisSteps.Chosen(state).Member) is not { } author)
            return "whoever wrote it is not in this run";
        return author.File.Receives.Contains("test-wanted") ? null : $"{author.Name}, who wrote this one, does not take `test-wanted` in its file";
    }

    /// <summary>The hypotheses still to choose among: a test that ruled one out leaves it out, and nothing writes a new ranking.</summary>
    public static Hypothesis[] Offered(DiagnosisState state)
    {
        return [
            .. state.Hypotheses.Where(hypothesis => !state.Tests.Any(test =>
                test.Round == state.RankedRound && test.Number == hypothesis.Number && test.Outcome == TestOutcome.Died)),
        ];
    }

    /// <summary>Whether the choice must also say which hypothesis is the person's: once a ranking, where there is anything to compare.</summary>
    public static bool AsksSameAs(DiagnosisState state, bool hunch) => !state.Matched && (hunch || state.EarlierClaim);

    private static string? RefusedChoice(DiagnosisState state, bool hunch, DiagnosisAnswer answer)
    {
        if (answer.Stop)
            return answer.SameAs is null ? null : "--same-as goes with --test";

        int[] offered = [.. Offered(state).Select(hypothesis => hypothesis.Number)];
        if (answer.Test != None && !(int.TryParse(answer.Test, out int test) && offered.Contains(test)))
            return offered.Length == 0 ? "no hypothesis is left to test: --test none, or --stop" : $"--test takes one of {string.Join(", ", offered)}, or none";

        if (!AsksSameAs(state, hunch))
            return answer.SameAs is null ? null : "--same-as is not asked here";
        if (answer.SameAs is null)
        {
            string what = hunch ? "what you suspect" : "what the report already claims";
            return answer.Test == None ? null : $"say which hypothesis says the same thing as {what}: --same-as <number|none>";
        }

        return answer.SameAs == None || (int.TryParse(answer.SameAs, out int same) && same >= 1 && same <= state.Hypotheses.Length)
            ? null
            : $"--same-as takes a number from 1 to {state.Hypotheses.Length}, or none";
    }

    public static DiagnosisState Apply(DiagnosisContext context, DiagnosisState state, DiagnosisAnswer answer)
    {
        PauseKind kind = state.Pause!.Kind;
        string[] asking = state.Asking;
        TestRun? doubted = state.Doubted;
        state = state with { Pause = null, Why = null, Seen = null, Doubted = null, Asking = [] };
        if (answer.Stop)
            return DiagnosisSteps.End(state, "you stopped it");

        switch (kind)
        {
            case PauseKind.Start:
                Keep(context, "hunch", answer.Hunch);
                Keep(context, "human-estimate", answer.Estimate);
                return state;
            case PauseKind.HeldPassage:
                return DiagnosisSteps.Defect(
                    state with { Allowed = [.. state.Allowed, .. asking] }, "a passage of a held piece was sent to a member, by your leave");
            case PauseKind.Choose:
                return Choose(state, answer);
            case PauseKind.TestFailed or PauseKind.Inconclusive:
                return answer switch
                {
                    { AsWritten: true } => DiagnosisSteps.Counted(
                        DiagnosisSteps.Defect(state, "a test its member says it changed was counted by your word, with its result in view"), doubted!),
                    { AnotherTest: true } => state with { Step = DiagnosisStep.NewTest, Tries = state.Tries + 1 },
                    { ChooseAgain: true } => DiagnosisSteps.Ask(state with { Chosen = null, Step = DiagnosisStep.Test }, PauseKind.Choose),
                    _ => DiagnosisSteps.Defect(state with { Step = DiagnosisStep.Criteria }, "built without a test that left the hypothesis standing"),
                };
            case PauseKind.Questions:
                Answered(context, state, answer.Answers);
                return state;
            case PauseKind.MapWrong:
                return MapAgain(context, state);
            case PauseKind.MapUnclear:
                return answer.MapAgain ? MapAgain(context, state) : state with { Step = DiagnosisStep.Commit };
            default:
                return state;
        }
    }

    private static DiagnosisState Choose(DiagnosisState state, DiagnosisAnswer answer)
    {
        if (answer.SameAs is not null)
            state = state with { Matched = true, SameAs = int.TryParse(answer.SameAs, out int same) ? same : null };

        return int.TryParse(answer.Test, out int test)
            ? state with { Chosen = test, Tries = state.Tries + 1, Step = DiagnosisStep.Test }
            : DiagnosisSteps.End(state, "you chose no hypothesis to test");
    }

    // The person's own words for what the specification left open become part of the decision, for the builder and the attack.
    private static void Answered(DiagnosisContext context, DiagnosisState state, string? answers)
    {
        if (string.IsNullOrWhiteSpace(answers))
            return;

        string decision = $"{DiagnosisSteps.Decision(DiagnosisSteps.Chosen(state))}\n\n## Answers to the open questions\n\n{answers.Trim()}";
        context.Folder.Pieces.Keep("decision", decision);
        context.Folder.Pieces.Keep("spec", DiagnosisSteps.Spec(context.Folder.Pieces.Find("system-map"), decision));
    }

    // Everything written on the map that proved wrong is dropped. `map-check` stays, for a map maker whose file asks for it.
    private static DiagnosisState MapAgain(DiagnosisContext context, DiagnosisState state)
    {
        context.Folder.Pieces.Replace(["system-map", "observation", "decision", "spec", "acceptance-criteria", "diff", "findings"], []);
        return state with { Round = state.Round + 1, Step = DiagnosisStep.Map, Chosen = null };
    }

    private static void Keep(DiagnosisContext context, string name, string? said)
    {
        if (PersonsWords.Say(said))
            context.Folder.Pieces.Keep(name, said!.Trim());
    }
}
