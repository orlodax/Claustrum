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
    /// <summary>The person has said to drop what the copy holds, so that the step the run is at can start over. `continue` sets it.</summary>
    public bool DiscardChange { get; init; }

    public async Task<DiagnosisOutcome> StartAsync(DiagnosisRequest request, MemberLibrary library, CancellationToken cancellationToken)
    {
        // Everything that can be refused is, before anything is written.
        SourceText report = SourceText.Open(platform, request.Report);
        (string top, string commit, string subject) = await DiagnosisWorktree.ExamineAsync(platform, request.Folder, cancellationToken);
        string[] uncommitted = await DiagnosisWorktree.UncommittedAsync(platform, top, cancellationToken);
        DiagnosisRoster roster = DiagnosisRoster.Load(platform, library, top);

        RunFolder folder = RunFolder.Create(platform);
        DiagnosisWorktree tree = new(platform, top, DiagnosisWorktree.PathFor(platform, folder.Id, top), commit) { Folder = folder };
        string branch;
        try
        {
            if (SyncRoot.Repo(top).IsInside(SyncRoot.Resolve(tree.Path)))
                throw new MetaconcertException($"the members' copy would be inside {top}: point CLAUSTRUM_HOME outside the repository");
            // Now, before anybody is paid: a change that could be put on no branch would end nowhere.
            branch = await tree.FreeBranchAsync(folder.Id, cancellationToken);
        }
        catch
        {
            folder.Delete();
            throw;
        }

        DiagnosisStore store = new(folder);
        DiagnosisContext context = new(platform, folder, store, roster, tree);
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
            Branch = branch,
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

            // An ended run has two things left to try: an entry the ledger would not take, and a report its process died before writing.
            if (state.Step == DiagnosisStep.Ended && state.LedgerWritten && store.Final() is { } written)
                return new DiagnosisOutcome(written, Waiting: false, RunStatus.Success);
            // Before the copy is read for the report, or for anything else.
            OrphanedMembers.Stop(folder, progress, OrphanedMembers.LongestGit, cancellationToken);

            DiagnosisContext context = ContextOf(folder, store, state);
            if (state.Step == DiagnosisStep.Ended)
                return await FinishAsync(context, state, cancellationToken);
            if (state.Pause is not { } pause)
                return await DriveAsync(context, state, cancellationToken);

            // Answered, and the process that took the answer did not get as far as saving what it led to.
            return store.Claimed(pause) is { } answer
                ? await ActAsync(context, state, answer, cancellationToken)
                : new DiagnosisOutcome(store.PauseText(pause), Waiting: true, RunStatus.Success);
        });
    }

    /// <summary>
    /// Where a run is, for a person who comes back to it. It moves nothing, so it needs no turn at the run. <paramref name="held"/> is
    /// <see cref="HeldAsync"/>'s: it names the command that goes on, in place of the plain one, which would be refused.
    /// </summary>
    public DiagnosisOutcome Show(string run, string? held = null)
    {
        string note = held is null ? "" : $"\n{held}";
        (_, DiagnosisStore store) = Open(run);
        DiagnosisState state = store.Load();
        if (state.Step == DiagnosisStep.Ended)
        {
            string over = store.Final() ?? $"Diagnosis {run} is over and its report was not written:\n  claustrum metaconcert continue {run}\n";
            return new DiagnosisOutcome(over + note, Waiting: false, RunStatus.Success);
        }

        if (state.Pause is { } pause)
        {
            string answered = store.Claimed(pause) is null ? "" : $"\nThis pause is answered and the run is not past it: `claustrum metaconcert continue {run}`.\n";
            return new DiagnosisOutcome(store.PauseText(pause) + answered + note, Waiting: true, RunStatus.Success);
        }

        string next = held is null ? $"  claustrum metaconcert continue {run}\n" : note;
        string failed = state.Failure is { } failure ? $"It stopped at the {state.Step} step: {failure}\n" : $"It is at the {state.Step} step, running or interrupted.\n";
        return new DiagnosisOutcome($"Diagnosis {run} waits for no answer. {failed}{next}", Waiting: false, RunStatus.Success);
    }

    /// <summary>
    /// What the step the run is at would refuse to drop, as a paragraph for the person; null where it would refuse nothing, or while
    /// another claustrum is working on the run.
    /// </summary>
    public async Task<string?> HeldAsync(string run)
    {
        (RunFolder folder, DiagnosisStore store) = Open(run);
        using FileStream? taken = store.TryLock();
        if (taken is null || !store.Exists)
            return null;

        DiagnosisState state = store.Load();
        DiagnosisWorktree tree = TreeOf(folder, state);
        try
        {
            return await AtStakeAsync(state, store, tree) is { } held ? CopyNote(held, tree.Path, run, state.Pause is not null) : null;
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return $"The copy in {tree.Path} could not be looked at: {ex.Message}\n";
        }
    }

    private static async Task<LooseWork?> AtStakeAsync(DiagnosisState state, DiagnosisStore store, DiagnosisWorktree tree)
    {
        // The commit step resets nothing, and dropping what a wrong map was built from was agreed when it was answered.
        if (state.Step is DiagnosisStep.Ended or DiagnosisStep.Commit || (state.Step == DiagnosisStep.Map && state.Built))
            return null;
        if (state.Step == DiagnosisStep.Build && store.Roster().In("build") is [DiagnosisMember builder, ..]
            && store.Result($"build-{state.Round}", builder.Name) is not null && await tree.IsOursAsync(CancellationToken.None))
            return null;

        CopyAt copy = state.Step == DiagnosisStep.Attack ? DiagnosisSteps.AtAttack(state) : DiagnosisSteps.Base(state);
        LooseWork held = await tree.AtRiskAsync(copy.Commit, copy.Tree, CancellationToken.None);
        return held.Nothing ? null : held;
    }

    private static string CopyNote(LooseWork held, string path, string run, bool atPause)
    {
        // At a pause `continue` only asks again: the refusal comes with the step the answer starts.
        string when = atPause
            ? "The step after your answer puts the copy back first, and is refused while that would lose it. Commit or copy what you want to keep; "
                + "after the refusal:"
            : "Going on puts the copy back first, and is refused while that would lose it. Commit or copy what you want to keep, then:";
        return $"The copy in {path} holds {held}.\n{when}\n"
            + $"  claustrum metaconcert continue {run} --discard-change\n"
            + "which drops uncommitted files and puts a commit made there on a branch first.\n";
    }

    /// <summary>Deletes the run's folder and its copy of the repository, never the branch holding its change.</summary>
    public async Task<string> ForgetAsync(string run, bool discardChange, CancellationToken cancellationToken)
    {
        (RunFolder folder, DiagnosisStore store) = Open(run);
        string kept = "";
        using (FileStream taken = store.TryLock() ?? throw Busy(run))
        {
            // A folder without a state is a reasoning run that was kept: it has no copy.
            if (store.Exists)
            {
                DiagnosisState state = store.Load();
                DiagnosisWorktree tree = TreeOf(folder, state);
                // What is deleted below is this run's folder of copies and nothing above it, whatever the repository's path looks like.
                string copies = DiagnosisWorktree.FolderFor(platform, run);
                if (Path.GetDirectoryName(tree.Path) != copies)
                    throw new MetaconcertException($"{tree.Path} is not in {copies}: nothing is deleted");

                // Before the copy is looked at: a process left running would still be writing into it.
                OrphanedMembers.Stop(folder, progress, OrphanedMembers.LongestGit, cancellationToken);
                await tree.UnstickAsync(run, cancellationToken);
                kept = await KeepOrRefuseAsync(state, tree, discardChange, cancellationToken);

                await tree.RemoveAsync(cancellationToken);
                if (Directory.Exists(copies))
                    Directory.Delete(copies, recursive: true);
            }
        }

        folder.Delete();
        return $"forgotten: {run}{kept}";
    }

    // Nothing that is only in the copy goes without the person saying so, whatever the run thinks it left there. A commit made in it is
    // put on a branch, which costs nothing; files are lost with --discard-change only.
    private static async Task<string> KeepOrRefuseAsync(
        DiagnosisState state, DiagnosisWorktree tree, bool discardChange, CancellationToken cancellationToken)
    {
        if (!discardChange && tree.SetAsideCopies() is [_, ..] aside)
            throw new MetaconcertException($"an earlier copy that git could not read is in {string.Join(", ", aside)}: look, then add --discard-change");

        LooseWork loose;
        try
        {
            loose = await tree.LooseAsync(state.Commit, cancellationToken);
        }
        catch (MetaconcertException unread)
        {
            return discardChange || !state.Built
                ? ""
                : throw new MetaconcertException($"{unread.Message}, so a change in it cannot be ruled out: --discard-change deletes it");
        }

        // Before anything was built, files that differ are what a test left behind.
        if (!discardChange && state.Built && loose.Files > 0)
        {
            string besides = state.Commit is null ? "" : $", besides the change on {state.Branch}";
            throw new MetaconcertException(
                $"the copy holds {loose}{besides}. It is in {tree.Path}: commit it there to keep it, or add --discard-change to lose it");
        }

        if (loose.Commit is not { } commit)
            return "";

        (string branch, _) = await tree.BranchAsync(state.Run, commit, cancellationToken);
        return $"\nA commit made in the copy was on no branch: it is now on {branch}.";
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
        // First: what outlived an interrupted claustrum must not write beside what starts now.
        OrphanedMembers.Stop(context.Folder, progress, OrphanedMembers.LongestGit, cancellationToken);
        await context.Tree.UnstickAsync(state.Run, cancellationToken);
        // And a branch a member had checked out when it was killed is the person's again.
        await context.Tree.DetachAsync(cancellationToken);
        state = state with { Failure = null };
        string[] allowed = state.Allowed;
        MemberRunner members = new(runner, context.Folder, backendConfig, TimeSpan.FromSeconds(state.TimeoutSeconds))
        {
            ClosedFiles = Closed(state, context.Tree),
            Allowed = passage => allowed.Contains(HeldPassages.Hash(passage)),
        };
        DiagnosisCrew crew = new(context, members, progress) { DiscardChange = DiscardChange };
        DiagnosisSteps steps = new(context, crew, progress);

        while (state.Step != DiagnosisStep.Ended)
        {
            // Saved before a builder starts: every way out of the step, a failure or a kill included, has to know the copy may hold a change.
            if (state.Step == DiagnosisStep.Build && !state.Built)
            {
                state = state with { Built = true };
                context.Store.Save(state);
            }

            try
            {
                // What was built on a map that proved wrong goes before the next one is drawn, as the question said it would.
                if (state.Step == DiagnosisStep.Map && state.Built)
                {
                    await crew.ReadyAsync(DiagnosisSteps.Base(state), agreed: true, cancellationToken);
                    state = state with { Built = false };
                    context.Store.Save(state);
                }

                state = await steps.NextAsync(state, cancellationToken);
                // It was said of the step the run stopped at, and of no later one.
                crew.DiscardChange = false;
                state = crew.Notes.Aggregate(state, DiagnosisSteps.Defect);
                crew.Notes.Clear();
            }
            catch (MetaconcertException held) when (held.Held.Length > 0)
            {
                state = DiagnosisSteps.Ask(state with { Asking = [.. held.Held.Select(HeldPassages.Hash).Distinct()] }, PauseKind.HeldPassage);
                return Persist(context, state, DiagnosisText.Held(state, held.Message, held.Held));
            }
            catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                return await FailedAsync(context, crew.Notes.Aggregate(state, DiagnosisSteps.Defect), ex);
            }

            if (state.Pause is not null)
                return Persist(context, state, DiagnosisText.For(context, state));
            context.Store.Save(state);
        }

        return await FinishAsync(context, state, cancellationToken);
    }

    // The question is on disk before the state that says it is waiting, so no reader finds the one without the other.
    private static DiagnosisOutcome Persist(DiagnosisContext context, DiagnosisState state, string question)
    {
        context.Store.WritePause(state.Pause!, question);
        context.Store.Save(state);
        return new DiagnosisOutcome(question, Waiting: true, RunStatus.Success);
    }

    private static async Task<DiagnosisOutcome> FailedAsync(DiagnosisContext context, DiagnosisState state, Exception failure)
    {
        context.Store.Save(state with { Failure = failure.Message });
        RunStatus status = failure is StepFailedException step && step.Status != RunStatus.Success ? step.Status : RunStatus.Failed;
        // Where the copy stopped it, the paragraph about the copy says why.
        string why = failure is CopyHeldException ? "" : $": {failure.Message}";
        string text = $"Diagnosis {state.Run} could not go past the {state.Step} step{why}\nWhat finished is kept.\n";
        LooseWork? held = null;
        try
        {
            held = await AtStakeAsync(state, context.Store, context.Tree);
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            // What failed may be what would be needed to look: the step refuses by itself when it can.
        }

        if (held is not null)
            return new DiagnosisOutcome(text + CopyNote(held, context.Tree.Path, state.Run, atPause: false), Waiting: false, status);

        string change = state.Built && state.Commit is null && state.Step is DiagnosisStep.Commit or DiagnosisStep.Attack
            ? $"The builder's change is in {context.Tree.Path}.\n"
            : "";
        return new DiagnosisOutcome($"{text}{change}To try the rest again:\n  claustrum metaconcert continue {state.Run}\n", Waiting: false, status);
    }

    private static async Task<DiagnosisOutcome> FinishAsync(DiagnosisContext context, DiagnosisState state, CancellationToken cancellationToken)
    {
        (string? left, string[] ignored) = await LeftInCopyAsync(context, state, cancellationToken);
        string? refusal = state.LedgerWritten ? null : DiagnosisLedger.Append(context, state);
        state = state with { LedgerWritten = refusal is null };
        string report = DiagnosisReport.Write(context, state, refusal, left, ignored);
        context.Store.WriteFinal(report);
        context.Store.Save(state);
        return new DiagnosisOutcome(report, Waiting: false, RunStatus.Success);
    }

    // What the report must not leave unsaid: a change that is in the copy and nowhere else.
    private static async Task<(string? Left, string[] Ignored)> LeftInCopyAsync(
        DiagnosisContext context, DiagnosisState state, CancellationToken cancellationToken)
    {
        // Before a builder, what a test leaves was put back after it.
        if (!state.Built && state.Round == 1)
            return (null, []);

        try
        {
            LooseWork loose = state.Built ? await context.Tree.LooseAsync(state.Commit, cancellationToken) : LooseWork.None;
            return (loose.Nothing ? null : loose.ToString(), await context.Tree.IgnoredAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return ($"what could not be looked at ({ex.Message})", []);
        }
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

    private DiagnosisContext ContextOf(RunFolder folder, DiagnosisStore store, DiagnosisState state)
    {
        return new(platform, folder, store, store.Roster(), TreeOf(folder, state));
    }

    private DiagnosisWorktree TreeOf(RunFolder folder, DiagnosisState state)
    {
        return new(platform, state.Repository, DiagnosisWorktree.PathFor(platform, state.Run, state.Repository), state.Base) { Folder = folder };
    }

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

    private static string Refused(DiagnosisState state, string pause)
    {
        return state.Pause is { } waiting ? $"pause {pause} is not the one the run waits on, which is {waiting.Id}: it was answered already"
            : state.Step == DiagnosisStep.Ended ? $"pause {pause} was answered already, and the run is over"
            : $"pause {pause} was answered already: `claustrum metaconcert continue {state.Run}` goes on if nothing is running it";
    }

    private static MetaconcertException Busy(string run) => new($"another claustrum is working on run {run}: wait for it to stop");
}
