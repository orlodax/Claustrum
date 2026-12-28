using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Git;
using Claustrum.Core.IO;
using Claustrum.Core.Jobs;
using Claustrum.Core.Json;
using Claustrum.Core.Live;
using Claustrum.Core.Model;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;
using Claustrum.Core.Report;
using Claustrum.Core.Tracing;

namespace Claustrum.Core;

// docs/PLAN.md A3: blind gate -> resolve backend -> Build -> snapshot -> ProcessRunner -> verify the
// worktree (isolated runs, R5) -> snapshot -> Parse -> ReportExtractor.Extract -> commit (isolated
// runs, #61) -> RunResult -> result.json -> delete temp files. "resolve" is the backend-name lookup in
// BackendRegistry, not Config.Resolve — the caller already produced ResolvedRole. Once ProcessRunner
// returns an outcome the backend process has definitely run, so everything from there on is wrapped:
// a throw in that section still yields a Failed RunResult and a written result.json instead of an
// unobserved crash or, on cancel/timeout, no result at all (NOTES.md "Runner always yields a result
// after the process ran").
public sealed partial class Runner(IPlatform platform, BackendRegistry backends, ProcessRunner processRunner)
{
    private static readonly TimeSpan cancelledPostRunBudget = TimeSpan.FromSeconds(5);

    public async Task<RunResult> RunAsync(RunRequest request, ResolvedRole role, RunOptions options, CancellationToken cancellationToken) =>
        await RunCoreAsync(request, role, options, jobOverride: null, cancellationToken);

    // MCP delegate_async (docs/PLAN.md §A6) needs the job id *before* the run finishes, so it must
    // create the JobPaths itself and hand it in here rather than letting RunCoreAsync create one —
    // this overload is that seam; the CLI's synchronous `run` never needs it (the 4-arg overload
    // above).
    public async Task<RunResult> RunAsync(RunRequest request, ResolvedRole role, RunOptions options, JobPaths job, CancellationToken cancellationToken) =>
        await RunCoreAsync(request, role, options, jobOverride: job, cancellationToken);

    /// <summary>
    /// A run refused before anything but its job directory existed: no process, no worktree — only the
    /// `result.json` a caller parsing `--json` must still find (issue #20: a `max_parallel` gate that
    /// times out waiting for a slot; #63: a `--branch` nobody can check out; #94: a cancel while queued
    /// or while the worktree is added, as a `cancelled` receipt). Same "nothing ran" shape
    /// and the same finish funnel as the BackendMissing and BudgetExceeded refusals this class builds
    /// internally; it is public because that caller decides *before* Runner is ever entered. A caller
    /// already holding an admission hands its <paramref name="reservation"/> in: it closes at $0, and
    /// is released here whatever the ledger write does. <paramref name="preRunIssues"/> are what the caller
    /// found at dispatch (#145): the receipt lists them as a run's would.
    /// </summary>
    public static async Task<RunResult> RefuseAsync(
        JobPaths job, ResolvedRole role, RunStatus status, string error, BudgetReservation? reservation = null, EnvironmentIssue[]? preRunIssues = null)
    {
        // F10: CompleteAsync releases the `.live` handle only after a ledger write that succeeded, and
        // ChargeAsync swallows a failed one — in the long-lived MCP server the handle stayed open.
        await using BudgetReservation? held = reservation;
        RunResult refused = NoProcessResult(job, role, status, error) with { EnvironmentIssues = preRunIssues is { Length: > 0 } ? preRunIssues : null };
        return await FinishAsync(job, held, refused, ran: false, options: null);
    }

    /// <summary>
    /// The checks <see cref="RunAsync(RunRequest, ResolvedRole, RunOptions, CancellationToken)"/> makes
    /// before anything exists on disk — the timeout, the brief with its attachments, the blind gate —
    /// for a caller that mints a job, cuts a worktree or waits for a slot first (F7). A rejection
    /// throws exactly as it would from RunAsync, with nothing minted.
    /// </summary>
    public static void Validate(RunRequest request, ResolvedRole role, IPlatform platform) => ValidatedBrief(request, role, platform);

    // 2026-09-14 review finding #7: the old single-expression overload evaluated
    // `JobDirectory.Create(platform)` as an *argument*, before the callee body ran — so
    // JobDirectory.Prune's deletion of old job dirs, and the job dir itself, existed before
    // ValidateTimeout/EnsureBlindGate ever ran. A routine blind-gate rejection left an empty
    // `~/.claustrum/jobs/<id>/` behind and had already pruned history. Creating `job` here, after
    // both checks, restores `main`'s original ordering while keeping delegate_async's pre-created
    // job id intact via `jobOverride`.
    private async Task<RunResult> RunCoreAsync(RunRequest request, ResolvedRole role, RunOptions options, JobPaths? jobOverride, CancellationToken cancellationToken)
    {
        string brief = ValidatedBrief(request, role, platform);

        // What rendering the role could not do as asked (#55) is the receipt's first warning.
        if (role.Warnings is { Length: > 0 } renderWarnings)
            options = options with { PreRunWarnings = [.. renderWarnings, .. options.PreRunWarnings ?? []] };

        brief = AppendIsolationTrailer(brief, options.Worktree);

        JobPaths job = jobOverride ?? JobDirectory.Create(platform);
        JobWorktreeInfo? worktree = options.Worktree;

        // docs/PLAN.md §D4: in a job tree the budget belongs to the tree, not to this run, so the
        // ledger decides before anything is written or spawned — a refusal must cost nothing. A caller
        // that had to decide even earlier, because it pays for isolation first (DelegateEngine's
        // max_parallel path), admits itself and hands the answer in; admitting a second time here would
        // reserve the same job twice. A ledger that cannot be reached at all is the symmetric case to
        // ChargeAsync's below: it leaves through the same funnel as a Failed result, not as a throw.
        BudgetAdmission? admission = options.Admission;
        if (admission is null && options.Tree is { } tree)
        {
            try
            {
                admission = await BudgetLedger.AdmitAsync(platform, tree, job.Id, role.Name, request.BudgetUsd);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                return await FinishAsync(job, reservation: null, FailureResult(job, role, outcome: null, ex), ran: false, options);
            }
        }

        // Held for the rest of this method, whoever claimed it: while this handle is open a sibling's
        // admission reserves this job's cap instead of handing the same dollars out twice (F2), and
        // from here on closing it is FinishAsync's job on every path.
        await using BudgetReservation? reservation = admission?.Reservation;

        if (admission is { Admitted: false })
            return await FinishAsync(job, reservation: null, NoProcessResult(job, role, RunStatus.BudgetExceeded, admission.Reason), ran: false, options);

        // Clamping here is what makes the tree cap hard per child: request.json below and the backend's
        // own --max-budget-usd carry the slice the ledger granted, not what was asked.
        if (admission is { EffectiveCap: { } granted })
            request = request with { BudgetUsd = granted };

        File.WriteAllText(job.SystemMd, role.SystemPrompt);
        File.WriteAllText(job.RequestJson, JsonSerializer.Serialize(request, ClaustrumJsonContext.Default.RunRequest));

        if (!backends.TryGet(role.Backend, out IBackend? backend))
            return await FinishAsync(job, reservation, MissingBackendResult(job, role, $"backend '{role.Backend}' is not registered"), ran: false, options);

        if (SealRefusal(backend, request, role, options) is { } sealRefusal)
            return await FinishAsync(job, reservation, NoProcessResult(job, role, RunStatus.Failed, sealRefusal), ran: false, options);

        // Record the resolved backend and model for `jobs follow` (issue #123).
        RecordBackend(job, backend, role);

        // #124: a live session needs a backend that can hold one and a role that can end it (a report block);
        // anything else runs as it always did. The report trailer comes last either way, and is the live one
        // for a live run: "a reply without it is rejected" would keep a role from ever asking a question.
        ILiveProtocol? liveProtocol = options.Live && role.HasReport ? backend.LiveProtocol : null;
        brief = liveProtocol is null ? AppendReportTrailer(brief, role) : AppendLiveTrailer(brief, role, options.ReplyTimeoutSeconds > 0);

        // Wrap OnStreamLine with the backend's stream formatter when --stream is active
        // and not in raw mode.
        Action<string>? streamLine = options.OnStreamLine;
        // Own local: a lambda that called `streamLine` would capture the variable it is assigned to and recurse into itself.
        Action<string>? writeLine = streamLine;
        if (writeLine is not null && !options.StreamRaw && backend.CreateStreamFormatter(request.Cwd) is { } formatter)
            streamLine = rawLine =>
            {
                string? formatted = formatter.FormatLine(rawLine);
                if (formatted is not null)
                    writeLine(formatted);
            };
        RunOptions runOptions = options with { OnStreamLine = streamLine };

        // NOTES.md "Runner's before-snapshot is now inside a guarded section too": a bad `cwd` or any
        // other pre-spawn failure here used to escape RunCoreAsync entirely. `spec` does not exist
        // yet if this fails, so there is nothing for a `finally` to clean up.
        WorktreeState before;
        ProcessSpec spec;
        ResolvedRun run;
        // An installed agent can start in a worktree subdirectory, but Git's status paths are root-relative.
        string snapshotCwd = role.AgentName is null ? request.Cwd : options.Worktree?.Path ?? request.Cwd;
        try
        {
            before = await WorktreeSnapshot.CaptureAsync(snapshotCwd, cancellationToken);
            run = new(role, brief, request.Cwd, request.BudgetUsd, request.ResumeSession, request.AttachFiles, request.Stream, job.SystemMd, job.Directory, request.Env, Live: liveProtocol is not null, ReadDirs: options.ReadDirs);
            spec = backend.Build(run);

            // The servers the run was given, beside the backend and model (#128).
            if (spec.McpServers is not null)
                RecordBackend(job, backend, role, spec.McpServers);

            if (spec.Warnings is { Length: > 0 } buildWarnings)
                runOptions = runOptions with { PreRunWarnings = [.. runOptions.PreRunWarnings ?? [], .. buildWarnings] };
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // A cancel during the before-snapshot is still a cancel, not a failure (PR #75's Windows CI).
            return await FinishAsync(job, reservation, NoProcessResult(job, role, RunStatus.Cancelled, ex.Message), ran: false, runOptions);
        }
        catch (Exception ex)
        {
            return await FinishAsync(job, reservation, FailureResult(job, role, outcome: null, ex), ran: false, runOptions);
        }

        // F5: a resumed session's export is cumulative, so the figure before this run is the baseline.
        PostRunContext postRunContext = new(spec, request.ResumeSession, job.Directory, runOptions.BackendConfig, runOptions.EnvPassthroughAll, Stdout: "");
        PreRunBaseline? baseline = backend is IPostRunHook preRun ? await PreRunBaselineAsync(preRun, postRunContext, cancellationToken) : null;

        // The baseline export swallows its own cancellation, so a cancel that landed there is seen here:
        // it ends like a cancel in the before-snapshot, not with a backend started on a cancelled run.
        if (cancellationToken.IsCancellationRequested)
        {
            DeleteTempFiles(spec.TempFiles);
            return await FinishAsync(job, reservation, NoProcessResult(job, role, RunStatus.Cancelled, new OperationCanceledException(cancellationToken).Message), ran: false, runOptions);
        }

        // A backend that resumes per turn (#124 stage 3a) is asked for each next process the way it was for the first: the
        // same run, resuming the session the last turn named, with the message in place of the brief.
        List<string[]> turnTempFiles = [];
        ProcessSpec ResumeTurn(string sessionId, string message)
        {
            ProcessSpec turnSpec = backend.Build(run with { Brief = message, ResumeSession = sessionId });
            turnTempFiles.Add(turnSpec.TempFiles);
            return turnSpec;
        }

        // An ACP backend (#130) holds one process for the whole run: its driver carries each next message to the agent instead, and is
        // what ProcessRunner feeds, wrapping the live session when there is one.
        Func<string, string, ProcessSpec>? resumeTurn = liveProtocol is not IResumeLiveProtocol ? null : backend is IDuplexBackend duplex ? duplex.CarryTurn : ResumeTurn;
        LiveSession? live = liveProtocol is null ? null : new LiveSession(job, liveProtocol, role.Blind, options.ReplyTimeoutSeconds, resumeTurn: resumeTurn);

        // #124 stage 3b: the role's `claustrum-note:` lines. A live session owns its file's numbering, so it writes them (LiveSession.RecordNote).
        NoteRecorder notes = new(job, live: live);
        IProcessLive? driver = backend is IDuplexBackend duplexBackend ? duplexBackend.CreateDriver(run, job, live) : live;

        ProcessOutcome outcome;
        try
        {
            outcome = await processRunner.RunAsync(
                spec, runOptions.BackendConfig, job, runOptions.EnvPassthroughAll, notes.Tap(streamLine), request.Timeout, cancellationToken, driver,
                runOptions.OnProcessStarted);
        }
        catch (BackendNotFoundException ex)
        {
            // Registered but not resolvable to a binary (docs/PLAN.md §A5 exit 3), as opposed to
            // the unregistered-name branch above — same BackendMissing status either way, so a
            // caller need not distinguish "no such backend" from "backend not on PATH".
            DeleteTempFiles(spec.TempFiles);
            DeleteTurnTempFiles(turnTempFiles);
            return await FinishAsync(job, reservation, MissingBackendResult(job, role, ex.Message), ran: false, runOptions);
        }

        try
        {
            // CancellationToken.None from here on: request.Timeout/cancellationToken already fired
            // to produce this outcome, and a cancelled after-snapshot would throw before any result
            // is ever written — the "Ctrl+C produces no result" bug this section exists to close.
            // R5: the worktree is verified before the after-snapshot, which in a worktree turned back
            // into a plain directory would read the main checkout's uncommitted edits into the receipt.
            // T3: the job's own worktree, only off its branch (a role stopped mid-rebase), is still read.
            WorktreeMismatch? mismatch = worktree is null ? null : await JobWorktree.VerifyAsync(worktree, CancellationToken.None);
            SnapshotDiff diff = new([], null, false);
            if (mismatch is null or { OwnWorktree: true })
            {
                WorktreeState after = await WorktreeSnapshot.CaptureAsync(snapshotCwd, CancellationToken.None);
                diff = await WorktreeSnapshot.DiffAsync(snapshotCwd, before, after, runOptions.DiffByteCapBytes, CancellationToken.None);
            }

            ParsedOutput parsed = backend.Parse(outcome.Stdout, outcome.Stderr, outcome.ExitCode);

            // A session that took several turns: the receipt's message is the last turn's, not every turn's text run together
            // (cost, usage and the session id keep the whole run, as the post-run hook's export is the whole session).
            if (outcome.LastTurn is { } lastTurn && lastTurn.Stdout.Length != outcome.Stdout.Length)
                parsed = parsed with { FinalMessage = backend.Parse(lastTurn.Stdout, lastTurn.Stderr, outcome.ExitCode).FinalMessage };

            // Issue #125: post-run enrichment for backends that can fetch cost/usage after the process has finished (opencode session
            // export). Runs before the result is built or charged. Best-effort: it never changes the run's status (a throw becomes a warning).
            // A cancelled job is enriched too (#127): a stream cut mid-turn has more step_start than step_finish and would be charged its cap.
            // No backend process is running by now (killed, or between turns); the hook gets 5 s, and only a clean answer is taken.
            string[]? postWarnings = null;
            bool cancelled = outcome.Termination == ProcessTermination.Cancelled;
            if (backend is IPostRunHook postRun && parsed.SessionId is { Length: > 0 })
            {
                using CancellationTokenSource? cancelledBudget = cancelled ? new(cancelledPostRunBudget) : null;
                PostRunResult? enriched;
                try
                {
                    enriched = await postRun.PostRunAsync(parsed, postRunContext with { Stdout = outcome.Stdout }, baseline, cancelledBudget?.Token ?? CancellationToken.None);
                }
                catch (Exception ex)
                {
                    enriched = new PostRunResult(null, null, $"post-run cost lookup failed ({ex.GetType().Name}: {ex.Message}): cost is what the run's own output gave");
                }

                // A cancelled job keeps what its own output gave when the hook had to fall back: today's figures, and no new warning.
                if (cancelled && enriched?.Warning is not null)
                    enriched = null;

                if (enriched is not null)
                {
                    if (enriched.CostUsd is not null)
                        parsed = parsed with { CostUsd = enriched.CostUsd };
                    if (enriched.Usage is not null)
                        parsed = parsed with { Usage = enriched.Usage };
                    if (enriched.Warning is { Length: > 0 })
                        postWarnings = [enriched.Warning];
                }
            }

            // A sealed role was never told of report blocks: one in its answer is quoted from what it read, and asks nobody anything.
            ExtractedReport extracted = role.Sealed is null ? ReportExtractor.Extract(parsed.FinalMessage) : new ExtractedReport(null, ReportStatus.Missing, []);
            DetectedIssues detected = DetectIssues(backend, outcome.Stdout, role.Permission, extracted.Report, request.Cwd, options.ReadDirs);
            RunStatus status = DetermineStatus(outcome, parsed);

            // Asked of the harness, not assumed from the flags: what a sealed run answered is no use if it was handed something else as well.
            string? sealBreach = status == RunStatus.Success && role.Sealed is { } seal ? backend.SealBreach(outcome.Stdout, seal) : null;
            if (sealBreach is not null)
                status = RunStatus.Failed;

            AskedForInput asked = ReadAsked(status, extracted, parsed.FinalMessage, role, live?.UnansweredQuestion);
            status = asked.Status;
            BranchReceipt branch = worktree is null
                ? new BranchReceipt(Commit: null, diff, Warnings: [])
                : await CommitWorkAsync(worktree, mismatch, role.Name, job, extracted.Report, diff, runOptions.DiffByteCapBytes);

            // #126: why it failed and whether it did any work first, which together say if a cast's fallback may take over. A worktree whose
            // files were not read (mismatch) says nothing about changes, and a live session that went past its first turn had a human in it.
            ErrorKind? errorKind = status == RunStatus.Failed ? parsed.ErrorKind ?? ErrorKind.Other : null;
            bool firstTurnOnly = outcome.LastTurn is null || outcome.LastTurn.Stdout.Length == outcome.Stdout.Length;
            bool? beforeAnyWork = status == RunStatus.Failed && parsed.ToolCallsCompleted is not null
                ? ProviderErrors.BeforeAnyWork(parsed.ToolCallsCompleted, branch.Changes.ChangedFiles, treeRead: mismatch is null or { OwnWorktree: true }, firstTurnOnly, parsed.Steps)
                : null;

            RunResult result = new(
                SchemaVersion: "1",
                JobId: job.Id,
                Status: status,
                Backend: role.Backend,
                Model: role.Model,
                Role: role.Name,
                FinalMessage: parsed.FinalMessage,
                ChangedFiles: branch.Changes.ChangedFiles,
                Diff: branch.Changes.Diff,
                DiffTruncated: branch.Changes.Truncated,
                SessionId: parsed.SessionId,
                CostUsd: parsed.CostUsd,
                Usage: parsed.Usage,
                ExitCode: outcome.ExitCode,
                LogPath: job.StdoutLog,
                DurationSeconds: outcome.Duration.TotalSeconds,
                Error: status is RunStatus.Success or RunStatus.NeedsInput ? null : sealBreach ?? outcome.Failure ?? parsed.FinalMessage,
                Raw: parsed.Raw,
                Report: extracted.Report,
                ReportStatus: extracted.Status,
                Warnings: [.. postWarnings ?? [], .. parsed.Warnings ?? [], .. extracted.Warnings, .. asked.Warnings, .. branch.Warnings, .. detected.Warnings],
                Commit: branch.Commit,
                Conversation: ConversationOf(job, live, notes),
                Questions: asked.Questions,
                ErrorKind: errorKind,
                ErrorDetail: errorKind is null ? null : parsed.ErrorDetail,
                BeforeAnyWork: beforeAnyWork,
                EnvironmentIssues: detected.Issues.Length > 0 ? detected.Issues : null,
                AuthSource: parsed.AuthSource,
                RoleSource: role.RoleSource);

            return await FinishAsync(job, reservation, result, ran: true, runOptions);
        }
        catch (Exception ex)
        {
            // `ran: true` — this catch only fires after ProcessOutcome came back, so the backend did
            // burn whatever it burned even though nothing downstream could read a cost out of it.
            return await FinishAsync(job, reservation, FailureResult(job, role, outcome, ex) with { Conversation = ConversationOf(job, live, notes) }, ran: true, runOptions);
        }
        finally
        {
            DeleteTempFiles(spec.TempFiles);
            DeleteTurnTempFiles(turnTempFiles);
        }
    }

    // #145: what the environment refused the run, from the backend's own trace and the role's report (NOTES.md "Environment issues").
    // A check that throws costs a warning, never the run's result; a trace that cannot be read still leaves the report's issues.
    private static DetectedIssues DetectIssues(IBackend backend, string stdout, PermissionPolicy permission, ClaustrumReport? report, string cwd, string[]? readDirs)
    {
        List<string> warnings = [];
        RunTrace? trace = null;
        try
        {
            trace = backend.Trace(stdout);
        }
        catch (Exception ex)
        {
            warnings.Add($"environment check: the {backend.Name} trace could not be read ({ex.GetType().Name}: {ex.Message}); environment_issues may be incomplete");
        }

        try
        {
            return new DetectedIssues(EnvironmentClassifier.Classify(trace, permission, report, cwd, readDirs), [.. warnings]);
        }
        catch (Exception ex)
        {
            warnings.Add($"environment check failed ({ex.GetType().Name}: {ex.Message}); environment_issues may be incomplete");
            return new DetectedIssues([], [.. warnings]);
        }
    }

    private sealed record DetectedIssues(EnvironmentIssue[] Issues, string[] Warnings);

    private static async Task<PreRunBaseline?> PreRunBaselineAsync(IPostRunHook hook, PostRunContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await hook.PreRunAsync(context, cancellationToken);
        }
        catch (Exception ex)
        {
            // Only a resumed run needs a baseline, and one that could not be read says so instead of vanishing.
            return context.ResumeSession is { Length: > 0 } ? new PreRunBaseline(null, null, $"{ex.GetType().Name}: {ex.Message}") : null;
        }
    }

    // Validate's steps and RunCoreAsync's first ones are this one method, so the two cannot drift.
    private static string ValidatedBrief(RunRequest request, ResolvedRole role, IPlatform platform)
    {
        ValidateTimeout(request);
        string brief = AppendAttachments(ResolveBrief(request, platform), request.AttachFiles, request.AttachmentsMustBeRegular, platform);
        EnsureBlindGate(role, brief);
        return brief;
    }

    private static void ValidateTimeout(RunRequest request)
    {
        if (request.Timeout is { } timeout && timeout <= TimeSpan.Zero)
            throw new RunRequestException("--timeout must be greater than zero");
    }

    private static string ResolveBrief(RunRequest request, IPlatform platform)
    {
        if (request.Brief is { Length: > 0 })
            return request.Brief;
        if (request.BriefFile is { Length: > 0 })
            return platform.ReadAllText(request.BriefFile);

        throw new ArgumentException("RunRequest must set either Brief or BriefFile", nameof(request));
    }

    // Why a sealed role cannot start, or null: a backend that cannot seal, or a setting that would hand the run something beside its brief.
    private static string? SealRefusal(IBackend backend, RunRequest request, ResolvedRole role, RunOptions options)
    {
        if (role.Sealed is null)
            return null;
        if (!backend.CanSeal)
            return $"backend '{backend.Name}' cannot start a sealed role: what else it hands a run was never measured";

        List<string> openings = [];
        if (role.AgentName is not null)
            openings.Add("an installed agent");
        if (role.UserMcp)
            openings.Add("the user's MCP servers");
        if (options.ReadDirs is { Length: > 0 })
            openings.Add("read dirs");
        if (request.ResumeSession is { Length: > 0 })
            openings.Add("an earlier session");
        if (request.AttachFiles.Length > 0)
            openings.Add("attached files");
        if (options.Worktree is not null)
            openings.Add("a note about its worktree");
        if (role.HasReport)
            openings.Add("a report to fill in");

        return openings.Count == 0 ? null : $"a sealed role cannot be given {string.Join(" or ", openings)}";
    }

    // Harness-neutral (docs/PLAN.md A2): every backend gets attachments the same way, appended to
    // the prompt text rather than passed as a native "file" concept most backends don't have.
    private static string AppendAttachments(string brief, string[] attachFiles, bool mustBeRegular, IPlatform platform)
    {
        if (attachFiles.Length == 0)
            return brief;

        string[] missing = [.. attachFiles.Where(path => !platform.FileExists(path))];
        if (missing.Length > 0)
            throw new RunRequestException($"--file not found: {string.Join(", ", missing)}");

        StringBuilder builder = new(brief);
        foreach (string path in attachFiles)
        {
            string text = mustBeRegular
                ? platform.ReadRegularFileText(path, out string? refusal) ?? throw new RunRequestException($"attachment {path}: {refusal}")
                : platform.ReadAllText(path);

            builder.Append("\n\n## Attached: ").Append(path).Append('\n').Append(text);
        }

        return builder.ToString();
    }

    // #62: isolation protects the worktree's files, not the operator's checkout around it — nothing on
    // disk stops a `cd ..` into it (a remediation builder switched its branch, 2026-10-08). Said in the
    // prompt, harness-neutrally, ahead of the report trailer so that one keeps the last position; the
    // deny list (JobWorktree.IsolationDeny, added by DelegateEngine) is the other half.
    private static string AppendIsolationTrailer(string brief, JobWorktreeInfo? worktree)
    {
        if (worktree is null)
            return brief;

        return $"{brief}\n\n---\n"
            + $"You are working in an isolated git worktree at `{worktree.Path}`, on branch `{worktree.Branch}`, already checked out. "
            + "Everything you do happens inside it. "
            + $"The repository's main checkout is `{worktree.MainCheckout}`: never cd into it, and never run `git checkout`, `git switch`, "
            + "`git reset`, `git stash` or anything else that changes its branch or files there; never remove this worktree. "
            + "`git checkout` and `git switch` are denied for this whole run; `git restore` undoes a change. "
            + $"Leave your changes in this worktree: whatever is uncommitted when you finish is committed on `{worktree.Branch}` "
            + "for you (you may commit yourself; never push).";
    }

    // Tester report: `## Report format` sitting last in a long system prompt got skipped on ~half
    // of trivial one-line tasks. This trailer restates the requirement at the position models honour
    // most — the end of the user prompt — on top of (not instead of) the system-prompt section.
    private static string AppendReportTrailer(string brief, ResolvedRole role) =>
        role.HasReport
            ? $"{brief}\n\n---\nFinish your reply with the mandatory ```claustrum-report fenced JSON block from your system prompt; a reply without it is rejected."
            : brief;

    // #124: in a live session a turn that ends without the report block is a question to the human, so the
    // trailer says so; a blind role is told it only reports, and a role nobody can answer is told that up front
    // instead of being invited to ask. NOTES.md "Live sessions" and "A question nobody answers".
    private static string AppendLiveTrailer(string brief, ResolvedRole role, bool someoneAnswers) => role.Blind
        ? $"{AppendReportTrailer(brief, role)} You cannot ask questions in this session: the review is blind, so put any doubt in your findings."
        : !someoneAnswers ? $"{AppendReportTrailer(brief, role)} {LiveSession.CannotAskTrailer}"
        : $"{brief}\n\n---\nThis is a live session with the human who started you. If you cannot go on without their answer, ask your question "
            + "and end your turn WITHOUT the claustrum-report block: their reply arrives as your next message. When the work is finished, "
            + "end your reply with the mandatory ```claustrum-report fenced JSON block from your system prompt; a turn that ends without it is taken as a question.";

    private static ConversationSummary? ConversationOf(JobPaths job, LiveSession? live, NoteRecorder? notes) =>
        live is not null ? new ConversationSummary(job.ConversationJsonl, live.Entries)
        : notes is { Count: > 0 } ? new ConversationSummary(job.ConversationJsonl, notes.Count)
        : null;

    // #124 stage 3b: a run that ended well but whose report says `needs_input` is a run that stopped to ask. A blind role never asks (its
    // doubts belong in findings), so its report's status is left alone and the receipt says it was not honoured.
    private static AskedForInput ReadAsked(RunStatus status, ExtractedReport extracted, string finalMessage, ResolvedRole role, string? unanswered)
    {
        ClaustrumReport? report = extracted.Report;

        // A live turn that asked and got no reply ended the job there: its whole text is the question. NOTES.md "A question nobody answers".
        if (status == RunStatus.Success && unanswered is not null)
            return new AskedForInput(RunStatus.NeedsInput, [new ReportQuestion("q1", unanswered.Trim(), [], AllowFreeForm: true)], [EndedWithoutReport]);

        // A report that stopped to ask but is not valid JSON, or was cut off before its fence closed (Missing), has no fields to read: the
        // whole message is the question, never a `success`. A role with no report to give (a Metaconcert member) only quotes one.
        string unread = extracted.Status switch
        {
            ReportStatus.Unparsed => report?.RawText ?? "",
            ReportStatus.Missing when role is { HasReport: true, Sealed: null } && finalMessage.LastIndexOf(ReportFence, StringComparison.Ordinal) is >= 0 and int at => finalMessage[(at + ReportFence.Length)..],
            _ => "",
        };
        if (status == RunStatus.Success && !role.Blind && NeedsInputStatus().IsMatch(unread))
            return new AskedForInput(RunStatus.NeedsInput, [new ReportQuestion("q1", finalMessage.Trim(), [], AllowFreeForm: true)], ["the report says needs_input but is cut off or not valid JSON: the whole last message is taken as the question"]);

        if (status != RunStatus.Success || report is not { NeedsInput: true })
            return new AskedForInput(status, null, []);

        if (role.Blind)
            return new AskedForInput(status, null, ["report status 'needs_input' ignored: a blind role cannot ask the human, its doubts belong in findings"]);

        ReportQuestion[] questions = report.Questions;
        return new AskedForInput(RunStatus.NeedsInput, questions, questions.Length == 0 ? ["report says needs_input but carries no readable questions: answer with free text"] : []);
    }

    // Only the report's own status, the first field of the shape every role copies: an architect's `delegations[]` have one each too.
    [GeneratedRegex("^\\s*\\{\\s*\"status\"\\s*:\\s*\"needs_input\"")]
    private static partial Regex NeedsInputStatus();

    private const string ReportFence = "```claustrum-report";

    private const string EndedWithoutReport =
        "the role ended a turn without its report and nobody replied: its last message is taken as its question; if it asks nothing, answer it to go on and finish with its report";

    private sealed record AskedForInput(RunStatus Status, ReportQuestion[]? Questions, string[] Warnings);

    // NOTES.md "Blind review is enforced, not requested".
    private static void EnsureBlindGate(ResolvedRole role, string brief)
    {
        if (!role.Blind)
            return;

        if (brief.Contains("## Context", StringComparison.Ordinal)
            || brief.Contains("## Plan", StringComparison.Ordinal)
            || brief.Contains("## Rationale", StringComparison.Ordinal)
            || ReportFencePattern().IsMatch(brief))
            throw new BlindGateException("blind role: brief carries rationale");
    }

    // Line-start (optional indent) + 3-or-more backticks + "claustrum-report" — a bare-word
    // substring match used to trip on any brief that merely mentioned the report format by name,
    // not just one that actually pasted a fence (docs/PLAN.md B3; ReportExtractor.FencePattern is
    // the deliberately-lenient sibling that finds this same fence in the backend's own output).
    [GeneratedRegex(@"^[ \t]*`{3,}claustrum-report\b", RegexOptions.Multiline)]
    private static partial Regex ReportFencePattern();

    private static RunResult MissingBackendResult(JobPaths job, ResolvedRole role, string errorMessage) =>
        NoProcessResult(job, role, RunStatus.BackendMissing, errorMessage);

    // "Nothing ran": no diff, no cost, no report, and exit -1 standing in for a process exit code that
    // never existed. The two BackendMissing call sites and §D4's BudgetExceeded refusal differ only in
    // status and message.
    private static RunResult NoProcessResult(JobPaths job, ResolvedRole role, RunStatus status, string? errorMessage) => new(
        SchemaVersion: "1",
        JobId: job.Id,
        Status: status,
        Backend: role.Backend,
        Model: role.Model,
        Role: role.Name,
        FinalMessage: "",
        ChangedFiles: [],
        Diff: null,
        DiffTruncated: false,
        SessionId: null,
        CostUsd: null,
        Usage: null,
        ExitCode: -1,
        LogPath: job.StdoutLog,
        DurationSeconds: 0,
        Error: errorMessage,
        Raw: null,
        Report: null,
        ReportStatus: ReportStatus.Missing,
        Warnings: [],
        RoleSource: role.RoleSource);

    // Status stays Failed here even for a termination that would otherwise map to Timeout/Cancelled
    // — this branch only runs when something *else* broke either before the process ever spawned
    // (`outcome` is then null: a bad `cwd`, `backend.Build` itself throwing) or after it already ran
    // (e.g. the after-snapshot's git process failed to spawn), so the termination enum alone would
    // misreport why the run has no diff/report.
    private static RunResult FailureResult(JobPaths job, ResolvedRole role, ProcessOutcome? outcome, Exception ex) => new(
        SchemaVersion: "1",
        JobId: job.Id,
        Status: RunStatus.Failed,
        Backend: role.Backend,
        Model: role.Model,
        Role: role.Name,
        FinalMessage: "",
        ChangedFiles: [],
        Diff: null,
        DiffTruncated: false,
        SessionId: null,
        CostUsd: null,
        Usage: null,
        ExitCode: outcome?.ExitCode ?? -1,
        LogPath: job.StdoutLog,
        DurationSeconds: outcome?.Duration.TotalSeconds ?? 0,
        Error: ex.Message,
        Raw: null,
        Report: null,
        ReportStatus: ReportStatus.Missing,
        Warnings: [],
        RoleSource: role.RoleSource);

    // #61: the runner, not the role, commits an isolated run's leftovers on its branch, for every status
    // once the process ran, so the work lives where `jobs clean` cannot destroy it. `commit` is the
    // branch tip whenever it moved, a role's own commits included, and the receipt's changes are then
    // the branch's delta from where the run started (F4). A git that refuses (no identity, a hook) or a
    // worktree that is not the job's, or is off its branch (`mismatch`: F6, T3), costs a warning, never
    // the run. No catch here since R4: CommitRunAsync guards each stage itself, so a failure after the
    // commit keeps it — NOTES.md "M4 wave 1: a delegate's work lands on its branch, and only there".
    // git's `add` stderr goes to the job's stderr.log when a path was left out of the commit (#74 round 4).
    private static async Task<BranchReceipt> CommitWorkAsync(
        JobWorktreeInfo worktree, WorktreeMismatch? mismatch, string role, JobPaths job, ClaustrumReport? report, SnapshotDiff snapshot, int diffByteCapBytes)
    {
        if (mismatch is not null)
            return JobWorktree.Unverified(worktree, mismatch, snapshot);

        return await JobWorktree.CommitRunAsync(worktree, CommitMessage(role, job.Id, report), snapshot, diffByteCapBytes, job.StderrLog, CancellationToken.None);
    }

    // The report's `summary` as the body is the line an architect reads in `git log` before rebasing.
    private static string CommitMessage(string role, string jobId, ClaustrumReport? report) =>
        SummaryOf(report) is { Length: > 0 } summary
            ? $"claustrum {role} {jobId}\n\n{summary}"
            : $"claustrum {role} {jobId}";

    private static string? SummaryOf(ClaustrumReport? report) =>
        report?.Data is { ValueKind: JsonValueKind.Object } data
        && data.TryGetProperty("summary", out JsonElement summary)
        && summary.ValueKind == JsonValueKind.String
            ? summary.GetString()?.Trim()
            : null;

    private static RunStatus DetermineStatus(ProcessOutcome outcome, ParsedOutput parsed) => outcome.Termination switch
    {
        ProcessTermination.TimedOut => RunStatus.Timeout,
        ProcessTermination.Cancelled => RunStatus.Cancelled,
        _ when parsed.IsError || outcome.ExitCode != 0 || outcome.Failure is not null => RunStatus.Failed,
        _ => RunStatus.Success,
    };

    // The one funnel every result leaves through: result.json is written, and a job the ledger admitted
    // also has its reservation closed with what the run really cost. Doing both here is what keeps the
    // two from drifting apart as paths are added, the way §D4's accounting would silently leak if one
    // `return` forgot to record. `ran` is the backend process having actually run — ChargeAsync needs
    // it to tell "cost 0 because nothing happened" from "no cost reported by a backend that did run".
    private static async Task<RunResult> FinishAsync(JobPaths job, BudgetReservation? reservation, RunResult result, bool ran, RunOptions? options)
    {
        // #60: stamped here, before result.json is written — the isolated caller used to add both to
        // the returned result after this had persisted it, so the receipt on disk named no branch. The
        // caller's pre-run warnings (#74 H7) go on here for the same reason.
        if (options?.Worktree is { } worktree)
            result = result with { Worktree = worktree.Path, Branch = worktree.Branch };
        if (options?.PreRunWarnings is { Length: > 0 } decided)
            result = result with { Warnings = [.. decided, .. result.Warnings] };
        if (options?.FallbackOf is { } retryOf)
            result = result with { FallbackOf = retryOf };

        // #145: what the caller found before the job started comes first; any issue at all means the result is not a clean success.
        if (options?.PreRunIssues is { Length: > 0 } dispatched)
            result = result with { EnvironmentIssues = [.. dispatched, .. result.EnvironmentIssues ?? []] };
        if (result is { Status: RunStatus.Success, EnvironmentIssues.Length: > 0 })
            result = result with { Status = RunStatus.SuccessWithIssues };

        if (reservation is { } claim)
            result = await ChargeAsync(claim, result, ran);

        // Whole or absent: a tree's hosts read the root's receipt to tell an architect that ended from one that crashed (TreeRootWatch).
        AtomicFile.WriteAllText(job.ResultJson, JsonSerializer.Serialize(result, ClaustrumJsonContext.Default.RunResult));
        return result;
    }

    // A ledger that cannot be written must not lose a finished run (NOTES.md "Runner always yields a
    // result after the process ran"), but the cost it drops makes the tree believe it has more left
    // than it does — too consequential to swallow, so it rides out on the result as a warning. The
    // charge itself gets one too when it falls back to the granted cap: cursor and copilot report no
    // cost at all (review finding F3), and a caller reading `cost_usd: null` deserves to know the tree
    // was charged anyway.
    private static async Task<RunResult> ChargeAsync(BudgetReservation reservation, RunResult result, bool ran)
    {
        try
        {
            await reservation.CompleteAsync(result.CostUsd, ran);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return result with
            {
                Warnings = [.. result.Warnings, $"budget ledger for tree '{reservation.TreeId}' not updated with this job's cost: {ex.Message}"],
            };
        }

        if (result.CostUsd is not null || !ran)
            return result;

        return result with
        {
            Warnings = [.. result.Warnings, $"cost not reported by backend '{result.Backend}'; "
                + $"charged the granted cap {BudgetLedger.Dollars(reservation.Cap)} to tree '{reservation.TreeId}'"],
        };
    }

    private static void DeleteTurnTempFiles(List<string[]> turnTempFiles)
    {
        foreach (string[] tempFiles in turnTempFiles)
            DeleteTempFiles(tempFiles);
    }

    private static void DeleteTempFiles(string[] tempFiles)
    {
        foreach (string tempFile in tempFiles)
            if (File.Exists(tempFile))
                File.Delete(tempFile);
    }

    // Written at job start so `jobs follow` can pick the right stream formatter while the job
    // is still running (issue #123). Uses Utf8JsonWriter directly (no separate DTO type needed).
    private static void RecordBackend(JobPaths job, IBackend backend, ResolvedRole role, string[]? mcpServers = null)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("backend", backend.Name);
            writer.WriteString("model", role.Model);

            // #124 stage 3 review F5: a continuation of this job (`jobs answer`) runs at the level the job ran at, not today's.
            writer.WriteString("permission", PermissionLevelParser.ToConfigString(role.Permission.Level));
            if (mcpServers is not null)
            {
                writer.WriteStartArray("mcp_servers");
                foreach (string server in mcpServers)
                    writer.WriteStringValue(server);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        File.WriteAllBytes(job.BackendJson, buffer.ToArray());
    }
}
