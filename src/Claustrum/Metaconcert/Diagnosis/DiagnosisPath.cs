using Claustrum.Core;
using Claustrum.Core.Config;
using Claustrum.Core.Model;
using Claustrum.Core.Platform;
using Claustrum.Roles.Sync;

namespace Claustrum.Metaconcert;

// The diagnosis of a bug whose cause is unknown, run across as many processes as it has pauses: everything a later one needs is in the run
// folder, and one process at a time may move a run (NOTES.md "Metaconcert: the diagnosis path").
internal sealed class DiagnosisPath(IPlatform platform, Runner runner, BackendConfig? backendConfig, Action<string> progress)
{
    public async Task<DiagnosisOutcome> StartAsync(DiagnosisRequest request, MemberLibrary library, CancellationToken cancellationToken)
    {
        // Everything that can be refused is, before anything is written.
        SourceText report = SourceText.Open(platform, request.Report);
        (string top, string commit, string subject) = await DiagnosisWorktree.ExamineAsync(platform, request.Folder, cancellationToken);
        string[] uncommitted = await DiagnosisWorktree.UncommittedAsync(platform, top, cancellationToken);
        DiagnosisRoster roster = DiagnosisRoster.Load(platform, library, top);

        RunFolder folder = RunFolder.Create(platform);
        string tree = DiagnosisWorktree.PathFor(platform, folder.Id, top);
        if (SyncRoot.Repo(top).IsInside(SyncRoot.Resolve(tree)))
        {
            folder.Delete();
            throw new MetaconcertException($"the members' copy would be inside {top}: point CLAUSTRUM_HOME outside the repository");
        }

        DiagnosisStore store = new(folder);
        DiagnosisContext context = new(platform, folder, store, roster, new DiagnosisWorktree(platform, top, tree, commit));
        using FileStream taken = store.TryLock() ?? throw Busy(folder.Id);
        if (report.Text is { } text)
            folder.Pieces.Keep("raw-report", text);
        else
            folder.Pieces.KeepFile("raw-report", report.Path, ".pdf");
        store.Save(roster);

        DiagnosisState state = new()
        {
            Run = folder.Id,
            Repository = top,
            Base = commit,
            Report = report.Path,
            Started = DateTimeOffset.UtcNow,
            TimeoutSeconds = request.TimeoutSeconds,
        };
        state = DiagnosisSteps.Ask(state, PauseKind.Start);
        return Persist(context, state, DiagnosisText.Start(context, state, subject, uncommitted));
    }

    public async Task<DiagnosisOutcome> AnswerAsync(string run, DiagnosisAnswer answer, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        (RunFolder folder, DiagnosisStore store) = Open(run);
        return await WithTheRunAsync(folder, store, async () =>
        {
            DiagnosisState state = store.Load();
            if (state.Pause is not { } pause || pause.Id != answer.Pause)
                throw new MetaconcertException(Refused(state, answer.Pause));

            DiagnosisContext context = ContextOf(folder, store, state);
            if (store.Claimed(pause) is not null)
                throw new MetaconcertException($"pause {pause.Id} was already answered: `claustrum metaconcert continue {run}` goes on from there");
            if (AnswerRules.Refusal(state, context.Roster, folder.Pieces.Held().ContainsKey("hunch"), answer) is { } refusal)
                throw new MetaconcertException(refusal);
            if (!store.Claim(answer))
                throw new MetaconcertException($"pause {pause.Id} was already answered");

            return await ActAsync(context, state with { TimeoutSeconds = timeoutSeconds ?? state.TimeoutSeconds }, answer, cancellationToken);
        });
    }

    public async Task<DiagnosisOutcome> ContinueAsync(string run, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        (RunFolder folder, DiagnosisStore store) = Open(run);
        return await WithTheRunAsync(folder, store, async () =>
        {
            DiagnosisState state = store.Load();
            if (timeoutSeconds is { } seconds)
                state = state with { TimeoutSeconds = seconds };

            // An ended run has one thing left to try: an entry the ledger would not take.
            if (state.Step == DiagnosisStep.Ended && state.LedgerWritten)
                return new DiagnosisOutcome(store.Final(), Waiting: false, RunStatus.Success);

            DiagnosisContext context = ContextOf(folder, store, state);
            if (state.Step == DiagnosisStep.Ended)
                return Finish(context, state);
            if (state.Pause is not { } pause)
                return await DriveAsync(context, state, cancellationToken);

            // Answered, and the process that took the answer did not get as far as saving what it led to.
            return store.Claimed(pause) is { } answer
                ? await ActAsync(context, state, answer, cancellationToken)
                : new DiagnosisOutcome(store.PauseText(pause), Waiting: true, RunStatus.Success);
        });
    }

    /// <summary>Where a run is, for a person who comes back to it. It moves nothing, so it needs no turn at the run.</summary>
    public DiagnosisOutcome Show(string run)
    {
        (_, DiagnosisStore store) = Open(run);
        DiagnosisState state = store.Load();
        if (state.Step == DiagnosisStep.Ended)
            return new DiagnosisOutcome(store.Final(), Waiting: false, RunStatus.Success);
        if (state.Pause is { } pause)
        {
            string answered = store.Claimed(pause) is null ? "" : $"\nThis pause is answered and the run is not past it: `claustrum metaconcert continue {run}`.\n";
            return new DiagnosisOutcome(store.PauseText(pause) + answered, Waiting: true, RunStatus.Success);
        }

        string failed = state.Failure is { } failure ? $"It stopped at the {state.Step} step: {failure}\n" : $"It is at the {state.Step} step, running or interrupted.\n";
        return new DiagnosisOutcome($"Diagnosis {run} waits for no answer. {failed}  claustrum metaconcert continue {run}\n", Waiting: false, RunStatus.Success);
    }

    /// <summary>Deletes the run's folder and its copy of the repository, never the branch holding its change.</summary>
    public async Task<string> ForgetAsync(string run, bool discardChange, CancellationToken cancellationToken)
    {
        (RunFolder folder, DiagnosisStore store) = Open(run);
        using (FileStream taken = store.TryLock() ?? throw Busy(run))
        {
            // A folder without a state is a reasoning run that was kept: it has no copy.
            if (store.Exists)
            {
                DiagnosisState state = store.Load();
                // The builder's change is in the copy only: git refused it, or the run stopped before committing it.
                if ((state.CommitFailure is not null || state.Step == DiagnosisStep.Commit) && !discardChange)
                    throw new MetaconcertException($"the change of this run is on no branch and only in {TreeOf(state).Path}: commit it there, or add --discard-change");

                await TreeOf(state).RemoveAsync(cancellationToken);
                string checkouts = Path.GetDirectoryName(TreeOf(state).Path)!;
                if (Directory.Exists(checkouts))
                    Directory.Delete(checkouts, recursive: true);
            }
        }

        folder.Delete();
        return $"forgotten: {run}";
    }

    private async Task<DiagnosisOutcome> ActAsync(DiagnosisContext context, DiagnosisState state, DiagnosisAnswer answer, CancellationToken cancellationToken)
    {
        // A run stopped before anything ran has nothing to keep and nothing to record.
        if (state.Pause!.Kind == PauseKind.Start && answer.Stop)
            return new DiagnosisOutcome($"Diagnosis {state.Run} stopped before anything ran. Nothing is kept.\n", Waiting: false, RunStatus.Success, Discard: true);

        DiagnosisState next = AnswerRules.Apply(context, state, answer);
        if (next.Pause is not null)
            return Persist(context, next, DiagnosisText.For(context, next));

        context.Store.Save(next);
        return await DriveAsync(context, next, cancellationToken);
    }

    private async Task<DiagnosisOutcome> DriveAsync(DiagnosisContext context, DiagnosisState state, CancellationToken cancellationToken)
    {
        state = state with { Failure = null };
        string[] allowed = state.Allowed;
        MemberRunner members = new(runner, context.Folder, backendConfig, TimeSpan.FromSeconds(state.TimeoutSeconds))
        {
            ClosedFiles = Closed(state, context.Tree),
            Allowed = passage => allowed.Contains(HeldPassages.Hash(passage)),
        };
        DiagnosisSteps steps = new(context, new DiagnosisCrew(context, members, progress), progress);

        while (state.Step != DiagnosisStep.Ended)
        {
            try
            {
                state = await steps.NextAsync(state, cancellationToken);
            }
            catch (MetaconcertException held) when (held.Held.Length > 0)
            {
                state = DiagnosisSteps.Ask(state with { Asking = [.. held.Held.Select(HeldPassages.Hash).Distinct()] }, PauseKind.HeldPassage);
                return Persist(context, state, DiagnosisText.Held(state, held.Message, held.Held));
            }
            catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                return Failed(context, state, ex);
            }

            if (state.Pause is not null)
                return Persist(context, state, DiagnosisText.For(context, state));
            context.Store.Save(state);
        }

        return Finish(context, state);
    }

    // The question is on disk before the state that says it is waiting, so no reader finds the one without the other.
    private static DiagnosisOutcome Persist(DiagnosisContext context, DiagnosisState state, string question)
    {
        context.Store.WritePause(state.Pause!, question);
        context.Store.Save(state);
        return new DiagnosisOutcome(question, Waiting: true, RunStatus.Success);
    }

    private static DiagnosisOutcome Failed(DiagnosisContext context, DiagnosisState state, Exception failure)
    {
        context.Store.Save(state with { Failure = failure.Message });
        RunStatus status = failure is StepFailedException step && step.Status != RunStatus.Success ? step.Status : RunStatus.Failed;
        string text = $"Diagnosis {state.Run} could not go past the {state.Step} step: {failure.Message}\n"
            + $"What finished is kept. To try the rest again:\n  claustrum metaconcert continue {state.Run}\n";
        return new DiagnosisOutcome(text, Waiting: false, status);
    }

    private static DiagnosisOutcome Finish(DiagnosisContext context, DiagnosisState state)
    {
        string? refusal = state.LedgerWritten ? null : DiagnosisLedger.Append(context, state);
        state = state with { LedgerWritten = refusal is null };
        string report = DiagnosisReport.Write(context, state, refusal);
        context.Store.WriteFinal(report);
        context.Store.Save(state);
        return new DiagnosisOutcome(report, Waiting: false, RunStatus.Success);
    }

    // One process at a time. The folder is deleted only after its lock is let go, which some systems require.
    private static async Task<DiagnosisOutcome> WithTheRunAsync(RunFolder folder, DiagnosisStore store, Func<Task<DiagnosisOutcome>> move)
    {
        DiagnosisOutcome outcome;
        using (FileStream taken = store.TryLock() ?? throw Busy(folder.Id))
            outcome = await move();
        if (outcome.Discard)
            folder.Delete();
        return outcome;
    }

    private (RunFolder, DiagnosisStore) Open(string run)
    {
        RunFolder folder = RunFolder.Open(platform, run) ?? throw new MetaconcertException($"no such run: {run}");
        return (folder, new DiagnosisStore(folder));
    }

    private DiagnosisContext ContextOf(RunFolder folder, DiagnosisStore store, DiagnosisState state) =>
        new(platform, folder, store, store.Roster(), TreeOf(state));

    private DiagnosisWorktree TreeOf(DiagnosisState state) =>
        new(platform, state.Repository, DiagnosisWorktree.PathFor(platform, state.Run, state.Repository), state.Base);

    // What no member may open: the report where it lies and as the copy holds it, which says what is suspected, and the ledger of earlier runs.
    private static string[] Closed(DiagnosisState state, DiagnosisWorktree tree)
    {
        string real = SyncRoot.Global(state.Report).RealPath;
        string relative = Path.GetRelativePath(SyncRoot.Resolve(state.Repository), real);
        bool inside = !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
        string[] closed =
        [
            state.Report,
            real,
            .. inside ? [Path.Combine(tree.Path, relative)] : Array.Empty<string>(),
            Path.Combine(tree.Path, ".metaconcert", "ledger.md"),
        ];
        return [.. closed.Distinct(StringComparer.Ordinal)];
    }

    private static string Refused(DiagnosisState state, string pause) =>
        state.Pause is { } waiting ? $"pause {pause} is not the one the run waits on, which is {waiting.Id}: it was answered already"
        : state.Step == DiagnosisStep.Ended ? $"pause {pause} was answered already, and the run is over"
        : $"pause {pause} was answered already: `claustrum metaconcert continue {state.Run}` goes on if nothing is running it";

    private static MetaconcertException Busy(string run) => new($"another claustrum is working on run {run}: wait for it to stop");
}
