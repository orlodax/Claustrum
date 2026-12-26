using Claustrum.Core.Model;
using Claustrum.Roles;

namespace Claustrum.Metaconcert;

// What each step of a run does, and where it leads: intake, map, hypothesise, the chosen test, criteria, build, commit, attack. A step
// either moves the state on or asks a question; a fixed order and no judgement (NOTES.md "Metaconcert: the diagnosis path").
internal sealed class DiagnosisSteps(DiagnosisContext context, DiagnosisCrew crew, Action<string> progress)
{
    private const string Replacement = "replacement-test";

    private PieceStore Pieces => context.Folder.Pieces;

    public async Task<DiagnosisState> NextAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        return state.Step switch
        {
            DiagnosisStep.Intake => await IntakeAsync(state, cancellationToken),
            DiagnosisStep.Map => await MapAsync(state, cancellationToken),
            DiagnosisStep.Hypothesise => await HypothesiseAsync(state, cancellationToken),
            DiagnosisStep.Test => await TestAsync(state, cancellationToken),
            DiagnosisStep.NewTest => await NewTestAsync(state, cancellationToken),
            DiagnosisStep.Criteria => await CriteriaAsync(state, cancellationToken),
            DiagnosisStep.Build => await BuildAsync(state, cancellationToken),
            DiagnosisStep.Commit => await CommitAsync(state, cancellationToken),
            DiagnosisStep.Attack => await AttackAsync(state, cancellationToken),
            _ => state,
        };
    }

    public static DiagnosisState Ask(DiagnosisState state, PauseKind kind)
    {
        return state with { Pauses = state.Pauses + 1, Pause = new DiagnosisPause(state.Pauses + 1, kind) };
    }

    public static DiagnosisState End(DiagnosisState state, string reason) => state with { Step = DiagnosisStep.Ended, Ended = reason, Pause = null };

    public static Hypothesis Chosen(DiagnosisState state) => state.Hypotheses[(state.Chosen ?? 1) - 1];

    /// <summary>The claim and what follows from it, and nothing else of the entry: why it was thought of reaches no member.</summary>
    public static string Decision(Hypothesis chosen)
    {
        return chosen.Predicts.Length == 0 ? chosen.Statement : $"{chosen.Statement}\n\nPredicts: {chosen.Predicts}";
    }

    /// <summary>What is being built: the whole map and the decision, each under a line naming where it comes from.</summary>
    public static string Spec(string? map, string decision)
    {
        return map is null ? $"## From decision\n\n{decision}" : $"## From system-map\n\n{map}\n\n## From decision\n\n{decision}";
    }

    private async Task<DiagnosisState> IntakeAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        await crew.ReadyAsync(Base(state), agreed: false, cancellationToken);
        KeepConventions();

        CrewAnswer[] answers = await crew.RunAsync("intake", Members("intake"), Base(state), cancellationToken);
        state = Tolerate(state, answers, "symptom-brief");
        Require("intake", answers, "symptom-brief");
        bool claim = QuarantineReader.Claims(Pieces.Held().GetValueOrDefault("quarantine")) is not null;
        return state with { Step = DiagnosisStep.Map, EarlierClaim = claim };
    }

    private async Task<DiagnosisState> MapAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        // A map drawn again redoes the map only: the task's shape and the forecast do not come from it.
        MemberFile[] members = [.. Members("map").Where(member => state.Round == 1 || member.Produces.Contains("system-map"))];
        CrewAnswer[] answers = await crew.RunAsync($"map-{state.Round}", members, Base(state), cancellationToken);
        state = Tolerate(state, answers, "system-map");
        if (members.Any(member => member.Produces.Contains("system-map")))
            Require($"map-{state.Round}", answers, "system-map");
        return state with { Step = DiagnosisStep.Hypothesise };
    }

    private async Task<DiagnosisState> HypothesiseAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        MemberFile[] members =
        [
            .. Members("hypothesise").Where(member =>
                state.Round == 1 || member.Produces.Contains("hypothesis-ranking") || member.Receives.Contains("system-map")),
        ];
        string key = $"hypothesise-{state.Round}";
        // Left behind by a replacement test that was interrupted, it would make its author write a test in place of hypotheses.
        Pieces.Replace(["test-wanted"], []);
        CrewAnswer[] answers = await crew.RunAsync(key, members, Base(state), cancellationToken);
        state = Tolerate(state, answers, "hypothesis-ranking");

        List<Hypothesis> found = [];
        List<string> unread = [];
        foreach (CrewAnswer answer in answers.Where(answer => answer.Member.Produces.Contains("hypothesis-ranking") && answer.Result is not null))
        {
            string ranking = answer.Result!.Pieces.GetValueOrDefault("hypothesis-ranking") ?? answer.Result.Text;
            Hypothesis[] read = HypothesisReader.Read(answer.Member.Name, ranking);
            if (read.Length == 0)
            {
                context.Store.Discard(key, answer.Member.Name);
                state = Defect(state, $"{answer.Member.Name} wrote no hypothesis that could be read");
            }
            else if (HypothesisReader.Unlisted(ranking, read) is [_, ..] missing)
            {
                // Said, since an entry under a heading nobody recognised is inside the one before it.
                string lost = $"{answer.Member.Name} ranks {string.Join(", ", missing)}, for which no entry could be read";
                unread.Add(lost);
                state = Defect(state, lost);
            }

            found.AddRange(read);
        }

        if (found.Count == 0)
            throw new StepFailedException(RunStatus.Failed, "no hypothesis could be read in any answer; `continue` asks again");

        Hypothesis[] numbered = [.. found.Select((hypothesis, at) => hypothesis with { Number = at + 1 })];
        state = state with { Hypotheses = numbered, Unread = [.. unread], RankedRound = state.Round, Matched = false, SameAs = null, Chosen = null };
        return Ask(state with { Step = DiagnosisStep.Test }, PauseKind.Choose);
    }

    private async Task<DiagnosisState> TestAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        Hypothesis chosen = Chosen(state);
        MemberFile[] testers = Members("falsify");
        string? unrunnable = testers.Length == 0 ? "no member of this run runs tests" : TestMessage.Refusal(chosen, state.Hypotheses);
        if (unrunnable is not null)
            return Untestable(state, unrunnable);

        Pieces.Keep("pre-registered-test", chosen.Test);
        Pieces.Keep("expected-outcomes", chosen.Outcome);
        string key = $"test-{state.Tries}";
        CrewAnswer[] answers = await crew.RunAsync(key, testers, Base(state), cancellationToken);
        state = Tolerate(state, answers, "observation");
        Require(key, answers, "observation");
        if (answers.All(answer => answer.NotStarted))
            return Untestable(state, answers[0].Failure!);

        string observation = Pieces.Find("observation") ?? "";
        string[] branches = Sections.All(observation, "BRANCH MATCHED");
        string[] said = [.. branches.Select(Sections.LoneWord).Distinct(StringComparer.Ordinal)];
        if (said is ["NOT-RUN"])
            return Untestable(state, "the member did not run it", Reason(branches[0]) is { Length: > 0 } reason ? $". {reason}" : "");
        // A test counts as run only as it was written and with a plain answer: anything else is no result at all.
        if (said is not (["P"] or ["Q"] or ["NONE"]))
        {
            string wrote = branches.Length == 0 ? "" : $", and it says:\n{TextBlocks.Quoted(string.Join("\n\n", branches))}";
            const string unclear = "the answer does not say which branch it matched: the first line under BRANCH MATCHED has to be P, Q, NONE or NOT-RUN alone";
            return Untestable(state, unclear, wrote, observation);
        }

        bool pKills = OutcomeMap.PKills(chosen.Outcome) is true;
        TestOutcome outcome = said is ["NONE"] ? TestOutcome.Inconclusive
            : said is ["P"] == pKills ? TestOutcome.Died
            : TestOutcome.Stood;
        TestRun run = new(state.RankedRound, chosen.Number, DiagnosisText.Plain(chosen.Statement, chosen.Member, state.Hypotheses), outcome, observation);

        // Whether a change is harmless ("none to the command, I timed it") is not the program's to guess: the person says it, or it is no result.
        string[] deviations = Sections.All(observation, "DEVIATIONS");
        if (deviations.Any(SectionSays.Something))
        {
            string changed = $". It says:\n{TextBlocks.Quoted(string.Join("\n\n", deviations))}";
            return Untestable(state with { Doubted = run }, "the member did not say that it ran as written", changed, observation);
        }

        if (deviations.All(string.IsNullOrWhiteSpace))
            state = Defect(state, "the member that ran the test wrote no DEVIATIONS section, so that it ran as written is not said");
        progress($"the test: the hypothesis {DiagnosisText.Said(outcome)}");
        return Counted(state, run);
    }

    /// <summary>What a test that counts does to the run.</summary>
    public static DiagnosisState Counted(DiagnosisState state, TestRun run)
    {
        state = state with { Tests = [.. state.Tests, run] };
        return run.Outcome switch
        {
            TestOutcome.Died => Ask(state with { Chosen = null }, PauseKind.Choose),
            TestOutcome.Stood => state with { Step = DiagnosisStep.Criteria },
            _ => Ask(state with { Why = "its result matches neither of the two that were written down", Seen = run.Seen }, PauseKind.Inconclusive),
        };
    }

    // What the member wrote under its verdict word.
    private static string Reason(string? section) => string.Join(' ', (section ?? "").Trim().Split('\n').Skip(1).Select(line => line.Trim()));

    // `why` is the program's own words, and goes to the ledger; `said`, the member's, goes to the person only.
    private static DiagnosisState Untestable(DiagnosisState state, string why, string said = "", string? seen = null)
    {
        return Ask(Defect(state with { Why = why + said, Seen = seen }, $"a test gave no result: {why}"), PauseKind.TestFailed);
    }

    // The member that wrote the hypothesis is asked for another test of it, and nothing it is sent says that anybody chose it.
    private async Task<DiagnosisState> NewTestAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        Hypothesis chosen = Chosen(state);
        MemberFile author = context.Roster.Find(chosen.Member)?.File ?? throw new StepFailedException(RunStatus.Failed, $"{chosen.Member} is not in this run");
        // Its answer is a test and no ranking: taken whole, under a name of its own. Its prompt is its file's, with nothing added.
        author = author with { Produces = [Replacement], Sections = [] };

        Pieces.Keep("test-wanted", Entry(chosen));
        string key = $"newtest-{state.Tries}";
        CrewAnswer[] answers = await crew.RunAsync(key, [author], Base(state), cancellationToken);
        Pieces.Replace(["test-wanted"], []);
        state = Tolerate(state, answers, Replacement);
        Require(key, answers, Replacement);

        (string test, string outcome) = HypothesisReader.ReadTest(answers[0].Result?.Text ?? "");
        if (test.Length == 0 || outcome.Length == 0)
            return Untestable(state, "the replacement has no Test and Outcome map");

        Hypothesis[] changed = [.. state.Hypotheses.Select(one => one.Number == chosen.Number ? one with { Test = test, Outcome = outcome } : one)];
        return state with { Hypotheses = changed, Step = DiagnosisStep.Test };
    }

    private async Task<DiagnosisState> CriteriaAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        string decision = Decision(Chosen(state));
        Pieces.Keep("decision", decision);
        Pieces.Keep("spec", Spec(Pieces.Find("system-map"), decision));

        MemberFile[] writers = Members("specify");
        if (writers.Length > 0)
        {
            string key = $"criteria-{state.Round}";
            CrewAnswer[] answers = await crew.RunAsync(key, writers, Base(state), cancellationToken);
            state = Tolerate(state, answers, "acceptance-criteria");
            Require(key, answers, "acceptance-criteria");
        }

        return Members("build").Length == 0
            ? End(state, "no member of this run builds")
            : Ask(state with { Step = DiagnosisStep.Build }, PauseKind.Questions);
    }

    private async Task<DiagnosisState> BuildAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        MemberFile builder = Members("build")[0];
        string key = $"build-{state.Round}";
        if (context.Store.Result(key, builder.Name) is not null && await ChangeLostAsync(state, cancellationToken))
            context.Store.Discard(key, builder.Name);

        // Its account quotes the map and the criteria it worked from, and the attack gets both: seen live, that is no leak of the account.
        Pieces.NoteEarlier("model-delta", builder.Produces);
        CrewAnswer[] answers = await crew.RunAsync(key, [builder], Base(state) with { Kept = true }, cancellationToken);
        if (answers[0].Result is null)
            throw new StepFailedException(answers[0].Status, answers[0].Failure ?? $"{builder.Name} gave no answer");

        string? check = Pieces.Find("map-check");
        // Going on unasked takes a plain HELD: "HELD, except ..." is a question for the person. A WRONG with words after it asks anyway.
        return Sections.LoneWord(check) == "HELD" ? state with { Step = DiagnosisStep.Commit }
            : string.Equals(Sections.FirstWord(check), "WRONG", StringComparison.OrdinalIgnoreCase) ? Ask(Defect(state with { Why = check }, "the builder found the map wrong"), PauseKind.MapWrong)
            : Ask(Defect(state with { Why = check }, $"{builder.Name} did not say whether the map held"), PauseKind.MapUnclear);
    }

    // A step of its own, so that what became of the change is saved before anybody who can fail is started.
    private async Task<DiagnosisState> CommitAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        if (await ChangeLostAsync(state, cancellationToken))
            return BuildAgain(state);
        if ((await context.Tree.DiffAsync(cancellationToken)).Trim().Length == 0)
        {
            bool ignored = (await context.Tree.IgnoredAsync(cancellationToken)).Length > 0;
            string nothing = ignored ? "the builder changed no file that git tracks" : "the builder changed nothing";
            return End(Defect(state, nothing), nothing);
        }

        Hypothesis chosen = Chosen(state);
        string statement = DiagnosisText.Plain(chosen.Statement, chosen.Member, state.Hypotheses).ReplaceLineEndings(" ");
        (string? commit, string? failure, bool moved) = await context.Tree.CommitAsync(
            $"metaconcert {context.Folder.Id}: {(statement.Length <= 72 ? statement : $"{statement[..72]}...")}", cancellationToken);
        if (moved)
            state = Defect(state, "the copy's HEAD was not where the run left it: the change was committed on top of the commit the run started from");
        // What the copy holds beyond the commit, or in its place: kept through the attack, and the person's afterwards.
        state = state with { Left = await context.Tree.SnapshotAsync(cancellationToken) };
        if (failure is not null)
            return Defect(state with { CommitFailure = failure, Step = DiagnosisStep.Attack }, "the repository refused the commit, so the change is on no branch");

        if (commit is not null)
        {
            (string branch, commit) = await context.Tree.BranchAsync(context.Folder.Id, commit, cancellationToken);
            state = state with { Branch = branch };
        }

        return state with { Commit = commit, CommitFailure = null, Step = DiagnosisStep.Attack };
    }

    private async Task<DiagnosisState> AttackAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        if (await ChangeLostAsync(state, cancellationToken))
            return BuildAgain(state);

        // Read from git: what the builder says it changed is not what is attacked.
        CopyAt copy = AtAttack(state);
        await crew.ReadyAsync(copy, agreed: false, cancellationToken);
        Pieces.Keep("diff", state.Commit is { } commit
            ? await context.Tree.DiffAsync(commit, cancellationToken)
            : await context.Tree.DiffAsync(cancellationToken));
        MemberFile[] attackers = Members("attack");
        if (attackers.Length > 0)
        {
            string key = $"attack-{state.Round}";
            CrewAnswer[] answers = await crew.RunAsync(key, attackers, copy, cancellationToken);
            state = Tolerate(state, answers, "findings");
            Require(key, answers, "findings");
        }

        return End(state, DiagnosisState.Reconciled);
    }

    // A change that was never committed is in the copy alone: without the copy the builder has to run again.
    private async Task<bool> ChangeLostAsync(DiagnosisState state, CancellationToken cancellationToken)
    {
        if (state.Commit is not null || await context.Tree.IsOursAsync(cancellationToken))
            return false;

        // A repository that cannot be reached makes any copy look foreign: that loses nothing, and nothing may be replaced.
        await context.Tree.RequireRepositoryAsync(cancellationToken);
        return true;
    }

    private DiagnosisState BuildAgain(DiagnosisState state)
    {
        progress("the copy holding the change is gone: building again");
        context.Store.Discard($"build-{state.Round}", Members("build")[0].Name);
        return state with { Step = DiagnosisStep.Build, CommitFailure = null, Left = null };
    }

    /// <summary>The copy as every step before the build's commit has it: the commit the run started from.</summary>
    public static CopyAt Base(DiagnosisState state) => new(state.Base);

    /// <summary>The copy as the attack has it: the change, committed or not, with whatever the commit step left there.</summary>
    public static CopyAt AtAttack(DiagnosisState state) => new(state.Commit ?? state.Base, state.Left);

    public static string Branch(string run) => $"metaconcert/{run}";

    // The repository's own instructions, as the `api` backend reads them: from the copy, inside its own folder only.
    private void KeepConventions()
    {
        List<string> warnings = [];
        RuleFile[] files = [.. RepositoryRules.Read(context.Tree.Path, warnings).Where(file => file.Text is not null)];
        foreach (string warning in warnings)
            progress($"warning: {warning}");
        if (files.Length > 0)
            Pieces.Keep("conventions", string.Join("\n\n", files.Select(file => $"## {file.Name}\n\n{file.Text}")));
    }

    private MemberFile[] Members(string phase) => [.. context.Roster.In(phase).Select(member => member.File)];

    // A member whose piece the run cannot go on without stops the step; any other is a defect of the run, and the run goes on.
    private static DiagnosisState Tolerate(DiagnosisState state, CrewAnswer[] answers, string needed)
    {
        foreach (CrewAnswer failed in answers.Where(answer => answer.Failure is not null))
        {
            // One that was never started is no reason to stop: `continue` would find the same nothing for it.
            if (failed.Member.Produces.Contains(needed) && !failed.NotStarted)
                throw new StepFailedException(failed.Status, failed.Failure!);
            state = Defect(state, $"failed: {failed.Failure}");
        }

        return state;
    }

    private void Require(string key, CrewAnswer[] answers, string piece)
    {
        if (Pieces.Find(piece) is not null)
            return;

        // Nobody to ask again, so the run goes on without the piece.
        string[] authors = [.. answers.Where(answer => answer.Member.Produces.Contains(piece) && !answer.NotStarted).Select(answer => answer.Member.Name)];
        if (authors.Length == 0)
            return;

        // An answer without the piece is no answer: it is dropped, so that `continue` asks for it again.
        foreach (string author in authors)
            context.Store.Discard(key, author);
        throw new StepFailedException(RunStatus.Failed, $"{string.Join(", ", authors)} wrote no {piece}; `continue` asks again");
    }

    public static DiagnosisState Defect(DiagnosisState state, string what)
    {
        return state.Defects.Contains(what) ? state : state with { Defects = [.. state.Defects, what] };
    }

    private static string Entry(Hypothesis hypothesis)
    {
        return string.Join('\n', new[]
        {
            hypothesis.Statement,
            Field("Mechanism", hypothesis.Mechanism),
            Field("Predicts", hypothesis.Predicts),
            Field("Test", hypothesis.Test),
            Field("Outcome map", hypothesis.Outcome),
        });
    }

    // As the member lays it out: a value of several lines starts under its label.
    private static string Field(string label, string value) => value.Contains('\n') ? $"- {label}:\n{value}" : $"- {label}: {value}";
}
