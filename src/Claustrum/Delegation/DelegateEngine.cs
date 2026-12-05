using System.Text.Json;
using Claustrum.Casts;
using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Git;
using Claustrum.Core.IO;
using Claustrum.Core.Jobs;
using Claustrum.Core.Model;
using Claustrum.Roles;
using Claustrum.Roles.Sync;

namespace Claustrum.Delegation;

// The pipeline docs/PLAN.md §A5 describes for `run`, now shared by CLI `run` and MCP `delegate`/
// `delegate_async` (extracted from RunCommand once MCP needed the same steps): load config -> the
// harness the role's tier model resolves to (--backend still wins) -> RoleRenderer.Render -> Config.
// Resolve -> RunRequest -> Runner.RunAsync. Cut in two at the job directory (issue #23): Prepare is
// everything decidable without one, RunAsync everything that needs one.
public static class DelegateEngine
{
    public const int DefaultTimeoutSeconds = 1800;

    // #124, owner's decision 2026-10-15: how long a question waits for its human before the role is told no human is available,
    // wherever a human can be expected to answer (a terminal, an MCP host's job_say).
    public const int DefaultReplyTimeoutSeconds = 1800;

    // The whole pipeline for a caller that has no job directory to lose: `run` and `delegate`, where
    // Runner mints one itself after the blind gate. ⚠ There is deliberately no
    // `RunAsync(DelegateRequest, JobPaths, …)` beside it — a caller that mints first must Prepare
    // first, or it is back to resolving config and role over a directory nothing will ever close
    // (issue #23). JobManager and `coordinate` take the PreparedDelegation overload for that reason.
    public static async Task<RunResult> RunAsync(DelegateRequest request, CancellationToken cancellationToken) =>
        await RunAsync(Prepare(request), job: null, cancellationToken);

    /// <summary>
    /// Everything this pipeline can decide — and refuse — before a job directory exists (issue #23):
    /// a malformed `claustrum.json`, a tier the role has no model class for, an unresolvable model
    /// alias, a role resolved to a harness its role.json does not list and an unknown permission all
    /// throw here, where the caller that would have minted the directory has not yet. Nothing on disk
    /// is written and no backend binary is looked up — only the registry's names are consulted.
    /// </summary>
    public static PreparedDelegation Prepare(DelegateRequest request)
    {
        // #122 item 1: refuse before anything else if neither the user config nor the repo's
        // claustrum.json exists — exit 2 before Config.Load itself does the same thing more
        // opaquely, and before any job directory is minted.
        Config.RequireInitialized(AppServices.Platform, request.Cwd);

        // Config first, then the harness the role's tier model resolves to, then Render — Render
        // must already know the harness it will run on (M1 review finding #2), not a placeholder
        // rendered against regardless of the real target.
        Config config = Config.Load(AppServices.Platform, request.Cwd);

        // #124 stage 3 review F5: a continuation resumes a session only the backend and model it began on can read, so it runs as the job
        // it continues did; if today's configuration would resolve the role differently, the receipt says so.
        string? pinWarning = null;
        if (request.Pin is { } pin)
        {
            pinWarning = PinDrift(config, request, pin);
            request = request with { Overrides = request.Overrides with { Backend = pin.Backend, Model = $"{pin.Backend}:{pin.Model}", Permission = pin.Permission ?? request.Overrides.Permission } };
        }

        string tierModelClass = AppServices.RoleRenderer.TierModelClass(request.Role, request.Tier, request.Cwd);
        string backendName = config.ResolveBackend(request.Role, tierModelClass, request.Overrides);
        RequireSupportedHarness(request.Role, backendName, request.Cwd);

        string harness = HarnessOf(backendName);
        (ResolvedRole resolved, string modelClass, string? sourceWarning) = ResolveRole(config, request, harness, request.Cwd);
        if (pinWarning is not null)
            request = request with { PreRunWarnings = [.. request.PreRunWarnings ?? [], pinWarning] };

        // #122 item 2, F9: warn whenever the role's final model — after flags, the cast, `roles` config and the
        // tier's class — came through a built-in default, unless a cast warning already said so for this role.
        // Keyed on that warning, not on a cast being active: a cast naming no model for the role warns nothing itself.
        string modelSpec = request.Overrides.Model ?? config.Merged.Roles?.GetValueOrDefault(request.Role)?.Model ?? modelClass;
        ModelResolution finalResolution = config.Describe(modelSpec);
        bool castWarned = request.CastName is { } castName
            && (request.PreRunWarnings ?? []).Any(warning => warning.StartsWith(CastModelLines.WarningPrefix(castName, request.Role), StringComparison.Ordinal));
        if (finalResolution.FromBuiltin && !castWarned)
        {
            string msg = finalResolution.Layer != ConfigLayer.Builtin && finalResolution.BuiltinHop is not null
                ? $"role '{request.Role}': {CastModelLines.ChainedBuiltinNote(finalResolution)}"
                : $"role '{request.Role}': model '{modelSpec}' resolved to the built-in default {resolved.Backend}:{resolved.Model}; {config.UserConfigPath} does not define it";
            request = request with { PreRunWarnings = [.. request.PreRunWarnings ?? [], msg] };
        }

        // docs/PLAN.md §D4: inside a job tree (CLAUSTRUM_PARENT_JOB, §D2) the cast's budget_usd is the
        // whole tree's, so it goes to the ledger instead of straight to this one run — Runner clamps
        // the child to what is left, which is why the per-run cap it starts from is only an explicit
        // --budget. A cast that says unlimited, or no cast and a config whose budget_usd is null
        // (#137), yields no tree budget to share, and no tree at all leaves the §D1 precedence exactly
        // as it was (NOTES.md "Tree budget accounting is a file ledger").
        decimal? configBudget = config.Merged.Defaults?.BudgetUsd?.Usd;
        decimal? treeBudget = CastResolution.ApplyBudget(flagBudget: null, request.CastBudget, configBudget);
        JobTreeBudget? tree = BudgetLedger.TreeIdFor(AppServices.Platform) is { } treeId && treeBudget is { } shared
            ? new JobTreeBudget(treeId, shared, Math.Max(1, request.MaxParallel ?? 1))
            : null;
        decimal? budgetUsd = tree is null
            ? CastResolution.ApplyBudget(request.Overrides.BudgetUsd, request.CastBudget, configBudget)
            : request.Overrides.BudgetUsd;

        int timeoutSeconds = request.Overrides.TimeoutSeconds ?? config.Merged.Defaults?.TimeoutSeconds ?? DefaultTimeoutSeconds;
        PermissionPolicy? requestPermission = request.Overrides.Permission is { } permissionValue
            ? new PermissionPolicy(RequirePermissionLevel(permissionValue), request.Overrides.Deny ?? [])
            : null;

        // #144/#146: what the user config lets the job read outside its tree and runs on its worktree, said here, before the job starts.
        // A backend that cannot reach the read dirs, or only read-write, is named now; the warnings stay off the request (resume.json).
        ProjectAccess access = ProjectAccess.Resolve(config.Merged, config.UserConfigPath, request.Cwd, AppServices.Platform);
        (string[] backendWarnings, EnvironmentIssue[] backendIssues) = AppServices.Backends.TryGet(resolved.Backend, out IBackend? target)
            ? access.ForBackend(target, resolved.Permission.Level)
            : ([], []);
        // Only a warning from the checkout that runs the job should reach stderr or the receipt.
        bool deferSourceWarning = RequestsWorktree(request);
        string[] sourceWarnings = deferSourceWarning || sourceWarning is null ? [] : [sourceWarning];
        string[] preRunWarnings = [.. request.PreRunWarnings ?? [], .. sourceWarnings, .. access.Warnings, .. backendWarnings];
        EnvironmentIssue[] preRunIssues = [.. access.Issues, .. backendIssues];

        BackendConfig? backendConfig = null;
        config.Merged.Backends?.TryGetValue(resolved.Backend, out backendConfig);
        RunOptions options = new(
            DiffByteCapBytes: request.DiffCapBytes,
            BackendConfig: backendConfig,
            EnvPassthroughAll: config.Merged.Defaults?.EnvPassthrough == "all",
            OnStreamLine: request.OnStreamLine,
            StreamRaw: request.StreamRaw,
            Tree: tree,
            PreRunWarnings: preRunWarnings.Length > 0 ? preRunWarnings : null,
            // #124: a live session needs a backend that holds a conversation (LiveProtocol); a request for any other is dropped here.
            Live: request.Live && AppServices.Backends.TryGet(resolved.Backend, out IBackend? liveBackend) && liveBackend.LiveProtocol is not null,
            ReplyTimeoutSeconds: request.ReplyTimeoutSeconds,
            FallbackOf: request.FallbackOf,
            ReadDirs: NullIfEmpty(access.ReadDirsFor(access.TopLevel ?? request.Cwd, WithGitCommonDir(resolved))),
            PreRunIssues: preRunIssues.Length > 0 ? preRunIssues : null);

        return new PreparedDelegation(request, resolved, options, budgetUsd, timeoutSeconds, requestPermission, access)
        {
            HarnessSourceConfig = config.RoleSourceFor(request.Role) == "harness" ? config : null,
            CallerSourceWarning = deferSourceWarning ? sourceWarning : null,
        };
    }

    private static (ResolvedRole Role, string ModelClass, string? Warning) ResolveRole(
        Config config, DelegateRequest request, string harness, string agentCwd, string? worktreePath = null)
    {
        (RenderedRole rendered, string? warning) = RenderForRun(config, request, harness, agentCwd, worktreePath);

        // Call-site data appended after rendering, never a template token (NOTES.md "A cast is call-site data, not a Core concept").
        if (request.SystemAppendix?.Trim() is { Length: > 0 } appendix)
        {
            string body = rendered.AgentName is null ? InsertAppendix(rendered.SystemBody, appendix) : $"{rendered.SystemBody}\n\n{appendix}";
            rendered = rendered with { SystemBody = body };
        }

        return (config.Resolve(rendered, request.Overrides), rendered.ModelClass, warning);
    }

    private static (RenderedRole Role, string? Warning) RenderForRun(
        Config config, DelegateRequest request, string harness, string agentCwd, string? worktreePath)
    {
        string? warning = null;
        if (config.RoleSourceFor(request.Role) == "harness")
        {
            HarnessAgentLookup lookup = new HarnessAgentLocator(AppServices.Platform).Find(request.Role, harness, agentCwd, request.Env);
            if (lookup.Agent is { } agent)
                return (AppServices.RoleRenderer.RenderHarnessAgent(request.Role, request.Tier, harness, request.Cwd, agent), null);

            string location = worktreePath is null ? "" : $" in worktree '{worktreePath}'";
            warning = $"role '{request.Role}': {harness} agent unavailable{location} ({lookup.Reason}); falling back to the Claustrum render";
        }
        return (AppServices.RoleRenderer.Render(request.Role, request.Tier, harness, request.Cwd), warning);
    }

    private static bool RequestsWorktree(DelegateRequest request) => request.Isolate || request.Branch is not null || request.MaxParallel > 1;

    // What today's configuration would run the role as, said when it is not what the continued job ran as. `request` is still the
    // unpinned one, so the resolution here is exactly what a plain run would have got.
    private static string? PinDrift(Config config, DelegateRequest request, ResumePin pin)
    {
        string was = Describe(pin.Backend, pin.Model, pin.Permission);
        try
        {
            string tierModelClass = AppServices.RoleRenderer.TierModelClass(request.Role, request.Tier, request.Cwd);
            string harness = HarnessOf(config.ResolveBackend(request.Role, tierModelClass, request.Overrides));
            (RenderedRole rendered, _) = RenderForRun(config, request, harness, request.Cwd, worktreePath: null);
            ResolvedRole today = config.Resolve(rendered, request.Overrides);
            string now = Describe(today.Backend, today.Model, pin.Permission is null ? null : PermissionLevelParser.ToConfigString(today.Permission.Level));
            return now == was ? null : $"job {request.ParentJobId} ran as {was}; today's configuration would run it as {now} — the continuation stays on {was}, the one its session belongs to";
        }
        catch (Exception ex) when (ex is ConfigException or RoleRenderException)
        {
            return $"job {request.ParentJobId} ran as {was}; today's configuration cannot resolve the role ({ex.Message}) — the continuation stays on {was}";
        }
    }

    private static string Describe(string backend, string model, string? permission) =>
        permission is null ? $"{backend}:{model}" : $"{backend}:{model} ({permission})";

    /// <summary>
    /// The checks <see cref="Runner"/> makes before it mints a job (timeout, brief and attachments, blind gate), for a caller
    /// that mints one itself to watch it run (#124): a refusal throws as it would from <see cref="RunAsync(PreparedDelegation, JobPaths?, CancellationToken)"/>
    /// and leaves no job directory.
    /// </summary>
    public static void Validate(PreparedDelegation prepared) =>
        Runner.Validate(BuildRunRequest(prepared, prepared.Request.Cwd), prepared.Role, AppServices.Platform);

    /// <summary>
    /// The half that needs a job: the concurrency gate a cast role with a numeric max_parallel pays for
    /// (#58: at every value, 1 included), worktree isolation with --branch (#63), from 2 or when the
    /// request asks for it (#74) — those two in place with a warning outside a git repository (H7) —
    /// then Runner.
    /// A <paramref name="job"/> of null lets Runner mint one after its own blind gate (the CLI `run`
    /// ordering); anything a caller minted itself is handed straight on, and its id fills
    /// <see cref="DelegateRequest.JobIdToken"/> here, at the last moment. A run that its provider refused before it did any work is
    /// retried once on the cast's fallback (#126, <see cref="FallbackRetry"/>); the receipt returned is then the retry's.
    /// </summary>
    public static Task<RunResult> RunAsync(PreparedDelegation prepared, JobPaths? job, CancellationToken cancellationToken) =>
        RunAsync(prepared, job, retryStarted: null, cancellationToken);

    /// <summary>
    /// The same, for a caller that must know which job it is running at any moment (the detached host's cancel watch): <paramref name="retryStarted"/>
    /// is told the retry and the job minted for it, after both exist and before the retry starts.
    /// </summary>
    internal static async Task<RunResult> RunAsync(PreparedDelegation prepared, JobPaths? job, Action<PreparedDelegation, JobPaths>? retryStarted, CancellationToken cancellationToken)
    {
        RunResult first = await RunOnceAsync(prepared, job, cancellationToken);
        return await FallbackRetry.RunAsync(prepared, first, Prepare, (retry, retryJob) =>
        {
            retryStarted?.Invoke(retry, retryJob);
            return RunOnceAsync(retry, retryJob, cancellationToken);
        });
    }

    /// <summary>
    /// <see cref="RunAsync(PreparedDelegation, JobPaths?, CancellationToken)"/> without the fallback: one job, for a front door that retries
    /// itself because a retry there is more than another dispatch (`coordinate`'s architect).
    /// </summary>
    internal static async Task<RunResult> RunOnceAsync(PreparedDelegation prepared, JobPaths? job, CancellationToken cancellationToken)
    {
        // #124 stage 3 review F2: a continuation takes the one answer its parent job has. Its job is minted here, after the checks Runner
        // would make before minting one (so a refusal leaves nothing behind), because the claim names it.
        string? parent = prepared.Request.ParentJobId;
        if (parent is not null)
        {
            if (job is null)
            {
                Validate(prepared);
                job = JobDirectory.Create(AppServices.Platform);
            }

            await ClaimAsync(prepared, job);
        }

        RunResult result;
        try
        {
            result = await DispatchAsync(prepared, job, cancellationToken);
        }
        catch (MachineryRefusedException)
        {
            ReleaseUnspent(parent, job);
            throw;
        }

        // A receipt with no process behind it (exit -1, no time spent) and no session: the backend never saw the answer, so it is still to give.
        if (result is { ExitCode: -1, SessionId: null, DurationSeconds: 0 })
            ReleaseUnspent(parent, job);

        if (result.Status == RunStatus.NeedsInput)
            RecordResumable(prepared.Request, job, result);

        return result;
    }

    /// <summary>
    /// Claims the answer of the job a continuation continues (F2), or refuses it as a machinery refusal: a failed receipt, the
    /// <c>refused</c> marker a detached host's waiter reads, and the exception that makes the front door exit 2. A no-op for a run that
    /// continues nothing. `coordinate` calls it first, before it touches the tree the job belongs to; a second call for the same job is a no-op.
    /// </summary>
    internal static async Task ClaimAsync(PreparedDelegation prepared, JobPaths job)
    {
        if (prepared.Request.ParentJobId is { } parent && JobAnswering.TryClaim(parent, job.Id, prepared.Request.Coordinate is not null) is { } refusal)
            throw await RefusedWithAsync(job, prepared.Role, refusal, prepared.Options.PreRunIssues);
    }

    private static void ReleaseUnspent(string? parent, JobPaths? job)
    {
        if (parent is not null && job is not null)
            JobAnswering.Release(parent, job.Id);
    }

    // #124 stage 3b: a job that came back asking can be continued with `jobs answer` / `coordinate --resume`, which rebuild the run from
    // this record and the receipt. The brief and the appendix are the two big parts a continuation replaces or re-renders, so they are not kept.
    // A write that fails costs the record, not the receipt: `jobs answer` then says the job has none.
    private static void RecordResumable(DelegateRequest request, JobPaths? job, RunResult result)
    {
        try
        {
            JobPaths? paths = job ?? JobDirectory.Open(AppServices.Platform, result.JobId);
            if (paths is null)
                return;

            AtomicFile.WriteAllText(paths.ResumeJson, JsonSerializer.Serialize(request with { Brief = "", SystemAppendix = null }, DelegationJsonContext.Default.DelegateRequest));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task<RunResult> DispatchAsync(PreparedDelegation prepared, JobPaths? job, CancellationToken cancellationToken)
    {
        DelegateRequest request = prepared.Request;
        if (!request.Isolate && request.Branch is null && request.MaxParallel is null or < 1)
            return await RunInPlaceAsync(prepared, job, cancellationToken);

        // F7: both paths below mint a job, cut a worktree or wait for a slot before Runner's own checks
        // run, so a brief Runner would reject is rejected here first: "a blind-gate rejection leaves no
        // job directory" holds on every path. Runner checks again; that is its last line.
        Runner.Validate(BuildRunRequest(prepared, request.Cwd), prepared.Role, AppServices.Platform);

        // #74 H7: with no repository there is no HEAD to cut a worktree from, and AddAsync failed after the
        // mint. `--branch` names a branch, so it stays on the isolated path and is refused there as before.
        bool isolated = RequestsWorktree(request);
        PreparedDelegation run = prepared;
        if (isolated && request.Branch is null && GitRootLocator.Find(request.Cwd, AppServices.Platform) is null)
        {
            string inPlace = $"no git repository at {request.Cwd}: ran in place, no worktree, no commit";
            string[] warnings = prepared.CallerSourceWarning is { } warning
                ? [.. prepared.Options.PreRunWarnings ?? [], warning, inPlace]
                : [.. prepared.Options.PreRunWarnings ?? [], inPlace];
            run = prepared with { Options = prepared.Options with { PreRunWarnings = warnings } };
            isolated = false;
        }

        if (isolated)
            return await RunIsolatedAsync(run, job ?? JobDirectory.Create(AppServices.Platform), cancellationToken);
        if (request.MaxParallel is null or < 1)
            return await RunInPlaceAsync(run, job, cancellationToken);

        // #104: the slot file is created under `.claustrum/locks`, which may be a link that leaves the repo.
        await RequireInsideAsync(request.Cwd, job, run.Role, LockPaths(request.Cwd, RoleConcurrencyGate.KeyFor(request.CastName, request.Role), 1), run.Options.PreRunIssues);

        // #58: max_parallel 1 — the one cap that does not isolate — is a cap too, so two runs of one cast
        // role queue instead of editing one tree at once; H7's fallback queues the same way whatever the
        // cap, as N in-place runs would read each other's edits into their receipts. No pre-admission here:
        // Runner admits itself under the slot held below — only isolation, which cuts a branch before
        // Runner runs, has to admit first. A job is minted for the refusal only, so Runner still mints the CLI's.
        RoleConcurrencyGate slot;
        try
        {
            slot = await AcquireSlotAsync(request, job, run.Role, cap: 1, run.TimeoutSeconds, run.Options.PreRunIssues, cancellationToken);
        }
        catch (TimeoutException ex)
        {
            return await Runner.RefuseAsync(job ?? JobDirectory.Create(AppServices.Platform), run.Role, RunStatus.Failed, ex.Message, preRunIssues: run.Options.PreRunIssues);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // 2026-10-13, #94: a cancel in the queue is a receipt too — it used to reach RunCommand as a bare
            // exit 130 with no document under --json and no result.json. Minted for it exactly as above.
            return await Runner.RefuseAsync(job ?? JobDirectory.Create(AppServices.Platform), run.Role, RunStatus.Cancelled, ex.Message, preRunIssues: run.Options.PreRunIssues);
        }

        await using RoleConcurrencyGate gate = slot;
        return await RunInPlaceAsync(run, job, cancellationToken);
    }

    // #62's deny half: an isolated run may not move any checkout's HEAD, natively enforced where the
    // harness has a deny mechanism, on top of the prompt trailer Runner adds. Internal for the tests.
    internal static ResolvedRole IsolatedRole(ResolvedRole role) =>
        role with { Permission = role.Permission with { Deny = [.. role.Permission.Deny.Union(JobWorktree.IsolationDeny, StringComparer.Ordinal)] } };

    private static async Task<RunResult> RunInPlaceAsync(PreparedDelegation prepared, JobPaths? job, CancellationToken cancellationToken)
    {
        PreparedDelegation bound = job is null ? prepared : prepared.ForJob(job.Id);
        RunRequest runRequest = BuildRunRequest(bound, bound.Request.Cwd);

        return job is null
            ? await AppServices.Runner.RunAsync(runRequest, bound.Role, bound.Options, cancellationToken)
            : await AppServices.Runner.RunAsync(runRequest, bound.Role, bound.Options, job, cancellationToken);
    }

    // max_parallel > 1 (docs/PLAN.md §D4), --branch (#63) or Isolate (#74): the job runs in its own git
    // worktree instead of directly in request.Cwd, behind the cast's cross-process cap when it has a
    // numeric max_parallel, however many separate `claustrum run` processes a spawned architect fans
    // out — and with --branch behind that branch's lock too (R1). `coordinate`'s architect takes no
    // slot, and is admitted only when `coordinate` itself runs inside a tree. Prepare's config/tier/
    // harness still read request.Cwd; installed agents and API house rules come from the job checkout.
    private static async Task<RunResult> RunIsolatedAsync(PreparedDelegation prepared, JobPaths job, CancellationToken cancellationToken)
    {
        PreparedDelegation bound = prepared.ForJob(job.Id);
        DelegateRequest request = bound.Request;
        ResolvedRole role = IsolatedRole(bound.Role);

        // F1: a continuation of an isolated job runs where that job did. claude happened to find a session from any directory (measured
        // 2026-10-15, 2.1.300, NOTES.md "Live sessions"), but the session records its cwd and its tool calls name paths under it, and a
        // checkout elsewhere frees that directory first. opencode keys its sessions by id, not by directory; cursor was not measured.
        string? home = request.WorktreeOf is { } named && request.Branch is not null && JobDirectory.IsJobId(named) ? named : null;
        string worktreePath = JobWorktree.PathFor(request.Cwd, home ?? job.Id);

        // #104: before anything is created — the worktree, the slot files, the branch lock.
        List<string> machinery = [worktreePath];
        if (request.MaxParallel is { } slots && slots >= 1)
            machinery.AddRange(LockPaths(request.Cwd, RoleConcurrencyGate.KeyFor(request.CastName, request.Role), slots));
        if (request.Branch is { } branched)
            machinery.AddRange(LockPaths(request.Cwd, JobWorktree.LockKeyFor(branched), 1));
        await RequireInsideAsync(request.Cwd, job, role, machinery, bound.Options.PreRunIssues);

        // Before the gate: a branch that does not exist is answered now, not after a wait for a slot.
        // #94: a cancel in any wait before the add is a `cancelled` receipt, never an exception over a
        // job that is already minted and would stay `pending` — the same shape as each refusal below.
        if (request.Branch is { } branch)
        {
            bool exists;
            try
            {
                exists = await JobWorktree.BranchExistsAsync(request.Cwd, branch, cancellationToken);
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested || ex is WorktreeInterruptedException)
            {
                return await Runner.RefuseAsync(job, role, RunStatus.Cancelled, ex.Message, preRunIssues: bound.Options.PreRunIssues);
            }

            if (!exists)
                return await Runner.RefuseAsync(job, role, RunStatus.Failed, JobWorktree.NoSuchBranch(request.Cwd, branch), preRunIssues: bound.Options.PreRunIssues);
        }

        RoleConcurrencyGate? slot = null;
        if (request.MaxParallel is { } cap && cap >= 1)
        {
            try
            {
                slot = await AcquireSlotAsync(request, job, role, cap, bound.TimeoutSeconds, bound.Options.PreRunIssues, cancellationToken);
            }
            catch (TimeoutException ex)
            {
                // issue #20: every other pre-spawn refusal on this path is a RunResult document, and an
                // architect parsing --json cannot read an exception on stderr. Nothing to undo — no
                // worktree, no branch, and admission comes after the gate, so no reservation exists yet.
                return await Runner.RefuseAsync(job, role, RunStatus.Failed, ex.Message, preRunIssues: bound.Options.PreRunIssues);
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
            {
                return await Runner.RefuseAsync(job, role, RunStatus.Cancelled, ex.Message, preRunIssues: bound.Options.PreRunIssues);
            }
        }

        await using RoleConcurrencyGate? gate = slot;

        // R1: one run per branch, from before its worktree is freed and added until its result.json is
        // written: git has no lock between "checked out elsewhere?" and `worktree add` (two parallel adds
        // of one branch succeeded 35/40, git 2.56), and two worktrees on one branch revert each other's
        // commits. Always after the slot, so no run holds what another waits for; before admission.
        RoleConcurrencyGate? branchLock = null;
        if (request.Branch is { } locked)
        {
            try
            {
                branchLock = await AcquireBranchLockAsync(request.Cwd, job, role, locked, bound.TimeoutSeconds, bound.Options.PreRunIssues, cancellationToken);
            }
            catch (TimeoutException ex)
            {
                return await Runner.RefuseAsync(job, role, RunStatus.Failed, $"--branch {locked}: another run on this branch outlasted the wait — {ex.Message}", preRunIssues: bound.Options.PreRunIssues);
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
            {
                // The slot above is released on this return by its `await using`.
                return await Runner.RefuseAsync(job, role, RunStatus.Cancelled, ex.Message, preRunIssues: bound.Options.PreRunIssues);
            }
        }

        await using RoleConcurrencyGate? branchGate = branchLock;

        // #104, again: the waits above can take minutes, and `.claustrum` may have become a link meanwhile. Before
        // admission, so a refusal here holds no reservation; the gates above are released by their `await using`.
        await RequireInsideAsync(request.Cwd, job, role, [worktreePath], bound.Options.PreRunIssues);

        // Binding, and before any isolation: this path cuts a branch and holds a slot before Runner
        // ever sees the request, so a job the ledger will refuse has to be refused here. The slot
        // comes first anyway — a reservation must never wait behind the gate, and a sibling that
        // finishes in that wait releases budget this job can then have.
        BudgetAdmission? admission = await TryAdmitAsync(bound.Options.Tree, job.Id, role.Name, bound.BudgetUsd);
        RunOptions isolatedOptions = bound.Options with { Admission = admission };

        if (admission is { Admitted: false })
        {
            // No worktree, no branch, no slot: Runner only writes the refusal's result.json, and
            // the `await using`s above dispose both a second time, which is a no-op.
            if (gate is not null)
                await gate.DisposeAsync();
            if (branchGate is not null)
                await branchGate.DisposeAsync();
            RunRequest refusedRunRequest = BuildRunRequest(bound, request.Cwd);
            return await AppServices.Runner.RunAsync(refusedRunRequest, role, isolatedOptions, job, cancellationToken);
        }

        JobWorktreeInfo? worktree = null;
        try
        {
            string jobsRoot = JobDirectory.ResolveRoot(AppServices.Platform);
            worktree = (request.Branch, home) switch
            {
                ({ } continued, { } homeJob) => await JobWorktree.ReopenAsync(request.Cwd, homeJob, continued, jobsRoot, cancellationToken),
                ({ } existing, null) => await JobWorktree.CheckOutBranchAsync(request.Cwd, job.Id, existing, jobsRoot, cancellationToken),
                _ => await JobWorktree.AddAsync(request.Cwd, job.Id, cancellationToken),
            };

            // #122: when the cast is per-developer (untracked/ignored by .gitignore), the worktree
            // cut from HEAD doesn't hold it. Copy it in so the architect (and every child it starts
            // with `claustrum run … --cast <name>` from that worktree) can find it. The committed
            // .gitignore rule that RequireReadyAsync now requires guarantees `git add -A` / commit
            // never picks up the copied file.
            if (request.WorktreeCastCopy is { } castToCopy && !CastStore.Exists(worktree.Path, castToCopy.Name))
                CastStore.Save(worktree.Path, castToCopy);

            // #55: API rule files come from the branch, fenced at the job's actual worktree.
            RulesAnchor anchor = new(request.Cwd, job.Id);
            if (bound.HarnessSourceConfig is null)
                role = AppServices.RoleRenderer.WithRulesFrom(role, worktree.Path, anchor);

            // #146: after the worktree exists and before the role starts, inside this try, so a cancel in a hook is a `cancelled`
            // receipt with the worktree undone. #144: the worktree's own read dirs, which hold the main checkout's git common dir.
            (string[] hookWarnings, EnvironmentIssue[] hookIssues) = bound.Access is { WorktreeHooks.Length: > 0 } hooked
                ? await WorktreeHook.RunAsync(hooked.WorktreeHooks, worktree.Path, AppServices.Platform, isolatedOptions.EnvPassthroughAll, cancellationToken)
                : ([], []);
            string runCwd = worktree.Path;
            string? sourceWarning = null;
            if (bound.HarnessSourceConfig is { } config)
            {
                string agentCwd = WorktreeAgentCwd(request.Cwd, worktree.Path);
                (ResolvedRole resolved, _, sourceWarning) = ResolveRole(config, request, HarnessOf(role.Backend), agentCwd, worktree.Path);
                PreparedDelegation rerendered = bound with { Role = resolved };
                role = AppServices.RoleRenderer.WithRulesFrom(IsolatedRole(rerendered.ForJob(job.Id).Role), worktree.Path, anchor);
                if (role.AgentName is not null)
                    runCwd = agentCwd;
            }

            RunRequest isolatedRunRequest = BuildRunRequest(bound, runCwd);
            string[] sourceWarnings = sourceWarning is null ? [] : [sourceWarning];
            RunOptions worktreeOptions = isolatedOptions with
            {
                Worktree = worktree,
                PreRunWarnings = NullIfEmpty([.. WithFreeWarning(isolatedOptions.PreRunWarnings, worktree) ?? [], .. hookWarnings, .. sourceWarnings]),
                PreRunIssues = NullIfEmpty([.. isolatedOptions.PreRunIssues ?? [], .. hookIssues]),
                ReadDirs = bound.Access is { } access ? NullIfEmpty(access.ReadDirsFor(worktree.Path, WithGitCommonDir(role))) : isolatedOptions.ReadDirs,
            };
            return await AppServices.Runner.RunAsync(isolatedRunRequest, role, worktreeOptions, job, cancellationToken);
        }
        catch (BranchRefusedException ex)
        {
            // A receipt, not a throw (F11), and after admission, so the reservation closes at $0
            // through Runner's funnel instead of waiting to be read as abandoned. No worktree is left.
            return await Runner.RefuseAsync(job, role, RunStatus.Failed, ex.Message, admission?.Reservation, preRunIssues: bound.Options.PreRunIssues);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested || ex is WorktreeInterruptedException)
        {
            // 2026-10-13, #94: a cancel before Runner ran — the add undid what it made itself (T1) — is a
            // `cancelled` receipt like Runner's own, with the reservation closed at $0 through its funnel.
            // The `worktree is not null` branch is unreachable today: Runner never throws a cancel (its
            // before-snapshot one is caught inside). Kept so a future throw cannot leave a worktree behind.
            string message = ex.Message;
            if (worktree is not null && await JobWorktree.TryRemoveAbandonedAsync(request.Cwd, worktree, CancellationToken.None) is { } cleanupFailure)
                message = $"{message} (and cleaning up {worktree.Path} failed: {cleanupFailure.Message})";

            return await Runner.RefuseAsync(job, role, RunStatus.Cancelled, message, admission?.Reservation, preRunIssues: bound.Options.PreRunIssues);
        }
        catch (Exception ex)
        {
            // Runner writes a result.json for everything that fails once the backend process has run,
            // so landing here means none was written — a failed `-b` add, an unwritable result.json after
            // the run (a cancel is the catch above, #94). Two things must be undone. The reservation,
            // because Runner closes it through its funnel but may never have received it; releasing the
            // handle is enough (the next admission reads the entry as abandoned, worth $0) and disposing
            // twice is harmless. And the worktree: `jobs clean` only removes those of finished jobs, so
            // one left here would never go — its branch too, unless the run moved it.
            if (admission?.Reservation is { } reservation)
                await reservation.DisposeAsync();

            if (worktree is not null && await JobWorktree.TryRemoveAbandonedAsync(request.Cwd, worktree, CancellationToken.None) is { } cleanupFailure)
                throw new AggregateException($"{ex.Message} (and cleaning up {worktree.Path} failed)", ex, cleanupFailure);
            throw;
        }
    }

    private static string WorktreeAgentCwd(string callerCwd, string worktree)
    {
        string root = GitRootLocator.Find(callerCwd, AppServices.Platform) ?? callerCwd;
        string mapped = Path.GetFullPath(Path.Combine(worktree, Path.GetRelativePath(root, callerCwd)));
        return !SyncRoot.Repo(worktree).Escapes(mapped) && Directory.Exists(mapped) ? mapped : worktree;
    }

    private static T[]? NullIfEmpty<T>(T[] items) => items.Length > 0 ? items : null;

    // #144 review: the git common dir is handed over only where it stays read-only. It is automatic, so a backend that would grant it
    // read-write (cursor, copilot at the edit levels) silently goes without it: a write there reaches every worktree's refs.
    private static bool WithGitCommonDir(ResolvedRole role) =>
        !(AppServices.Backends.TryGet(role.Backend, out IBackend? backend) && backend.ReadDirsWritableAt(role.Permission.Level));

    // #106: trash a `--branch` free could not delete rides on the receipt as a warning, never a failure.
    private static string[]? WithFreeWarning(string[]? warnings, JobWorktreeInfo worktree) =>
        worktree.FreeWarning is { } freed ? [.. warnings ?? [], freed] : warnings;

    private static IEnumerable<string> LockPaths(string cwd, string key, int slots) =>
        Enumerable.Range(0, slots).Select(slot => RoleConcurrencyGate.SlotPath(cwd, key, slot));

    // #104: a committed `.claustrum -> outside` would put the job worktree and the lock files outside the repo.
    // Refused with a failed receipt (a job is minted for it if the caller has none) and an exception for exit 2.
    // Rooted at the cwd the run uses, never the git root: over-refusing beats a stray write.
    // #145: every refusal below carries the dispatch issues of the run it refuses (PreRunIssues), as Runner's own receipts do.
    private static async Task RequireInsideAsync(string cwd, JobPaths? job, ResolvedRole role, IEnumerable<string> paths, EnvironmentIssue[]? preRunIssues)
    {
        SyncRoot root = SyncRoot.Repo(cwd);
        if (paths.FirstOrDefault(root.Escapes) is { } escaping)
            throw await RefusedAsync(job, role, escaping, preRunIssues);
    }

    private static async Task<MachineryRefusedException> RefusedAsync(JobPaths? job, ResolvedRole role, string escaping, EnvironmentIssue[]? preRunIssues)
    {
        string error = $"refused: {escaping} resolves outside the working directory ({SyncRoot.Resolve(escaping)}); `.claustrum` is a link that leaves it, "
            + "and a run's worktree and lock files are never created through one";
        return await RefusedWithAsync(job ?? JobDirectory.Create(AppServices.Platform), role, error, preRunIssues);
    }

    private static async Task<MachineryRefusedException> RefusedWithAsync(JobPaths refused, ResolvedRole role, string error, EnvironmentIssue[]? preRunIssues)
    {
        // Before the receipt: a tree's `run` waits on a detached host, and the waiter that finds the receipt must already find this (exit 2, as in-process).
        File.WriteAllText(refused.RefusedMarker, error);
        return new MachineryRefusedException(await Runner.RefuseAsync(refused, role, RunStatus.Failed, error, preRunIssues: preRunIssues));
    }

    // The gate asks before it creates each path (the directory, every slot file it tries), so a link that appeared
    // during the wait is caught on the next poll. Thrown out of the gate, turned into the receipt by the callers.
    private sealed class EscapedException(string path) : Exception
    {
        public string Path { get; } = path;
    }

    private static Action<string> Fence(string cwd)
    {
        SyncRoot root = SyncRoot.Repo(cwd);
        return path =>
        {
            if (root.Escapes(path))
                throw new EscapedException(path);
        };
    }

    private static async Task<RoleConcurrencyGate> AcquireSlotAsync(
        DelegateRequest request, JobPaths? job, ResolvedRole role, int cap, int timeoutSeconds, EnvironmentIssue[]? preRunIssues, CancellationToken cancellationToken)
    {
        try
        {
            return await RoleConcurrencyGate.AcquireAsync(
                request.Cwd, RoleConcurrencyGate.KeyFor(request.CastName, request.Role), cap, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken, Fence(request.Cwd));
        }
        catch (EscapedException ex)
        {
            throw await RefusedAsync(job, role, ex.Path, preRunIssues);
        }
    }

    private static async Task<RoleConcurrencyGate> AcquireBranchLockAsync(
        string cwd, JobPaths job, ResolvedRole role, string branch, int timeoutSeconds, EnvironmentIssue[]? preRunIssues, CancellationToken cancellationToken)
    {
        try
        {
            return await RoleConcurrencyGate.AcquireAsync(cwd, JobWorktree.LockKeyFor(branch), 1, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken, Fence(cwd));
        }
        catch (EscapedException ex)
        {
            throw await RefusedAsync(job, role, ex.Path, preRunIssues);
        }
    }

    // An ACP backend renders the role for its harness (`opencode`), the name role.json `harnesses` lists (#130); an unknown name is its own.
    private static string HarnessOf(string backend) => AppServices.Backends.TryGet(backend, out IBackend? chosen) ? chosen.Harness : backend;

    // role.json `harnesses` is where a role is written to run (#43): anywhere else the role runs without
    // the tools it needs (the browser roles list claude and opencode, #135), so it is refused here, before
    // Render and before any job exists. Only a backend Claustrum knows is checked, by its harness
    // (`acp-opencode` plays opencode's roles, #130): an unknown name is left to Render (a part a role
    // cannot supply fails there) or to Runner's backend_missing, as before. Cast entries arrive as
    // overrides, so the message cannot tell a flag from the cast and names every source.
    private static void RequireSupportedHarness(string role, string backendName, string cwd)
    {
        if (!AppServices.Backends.TryGet(backendName, out IBackend? backend))
            return;

        string harness = backend.Harness;
        string[] supported = AppServices.RoleLibrary.LoadRole(role, cwd).Definition.Harnesses;
        if (!supported.Contains(harness, StringComparer.Ordinal))
        {
            string resolved = harness == backendName ? $"'{harness}'" : $"'{backendName}' (harness '{harness}')";
            throw new RoleRenderException(
                $"role '{role}' runs on {string.Join(", ", supported)} only (its role.json `harnesses`), but this run resolved it to "
                + $"{resolved} through --backend/--model, the cast or claustrum.json — point it at one of those there; or, if this "
                + $"repo ships the role's parts for '{harness}', add it to `harnesses` in .claustrum/roles/{role}/role.json");
        }
    }

    // Above `## House rules`, not after it: dead-last in a ~23 KB system prompt is the position
    // RoleRenderer.ComposeSystemBody measured as skippable (its comment carries the tester report),
    // which is why `## Report format` was moved off the end too. A body without that heading — one
    // no RoleRenderer composed — keeps the plain append.
    private static string InsertAppendix(string systemBody, string appendix)
    {
        int houseRules = systemBody.IndexOf("\n## House rules\n", StringComparison.Ordinal);
        return houseRules < 0
            ? $"{systemBody}\n\n{appendix}"
            : $"{systemBody[..houseRules].TrimEnd()}\n\n{appendix}\n{systemBody[houseRules..]}";
    }

    // The isolated path's own admission, under the ledger's lock and binding — the earlier
    // PeekRemainingAsync here was not, and a sibling finishing in the gap between peek and admission
    // let a job run directly in the caller's cwd, outside both the worktree and the concurrency cap
    // (review finding). Null means "no tree at all, or a ledger that could not be read": Runner then
    // admits under the slot this caller is still holding, which turns a ledger error back into its
    // Failed result and keeps a transient one from running this job un-isolated.
    private static async Task<BudgetAdmission?> TryAdmitAsync(JobTreeBudget? tree, string jobId, string role, decimal? requestedCap)
    {
        if (tree is not { } active)
            return null;

        try
        {
            return await BudgetLedger.AdmitAsync(AppServices.Platform, active, jobId, role, requestedCap);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static RunRequest BuildRunRequest(PreparedDelegation prepared, string cwd) => new(
        Role: prepared.Request.Role,
        Brief: prepared.Request.Brief,
        BriefFile: null,
        Cwd: cwd,
        Backend: prepared.Request.Overrides.Backend,
        Model: prepared.Request.Overrides.Model,
        Effort: prepared.Request.Overrides.Effort,
        Permission: prepared.Permission,
        BudgetUsd: prepared.BudgetUsd,
        Timeout: TimeSpan.FromSeconds(prepared.TimeoutSeconds),
        ResumeSession: prepared.Request.ResumeSession,
        AttachFiles: prepared.Request.AttachFiles,
        Env: prepared.Request.Env,
        Stream: prepared.Request.Stream,
        AttachmentsMustBeRegular: prepared.Request.AttachmentsMustBeRegular,
        ParentJobId: prepared.Request.ParentJobId,
        FallbackOf: prepared.Request.FallbackOf);

    // The CLI's --permission option already validates against the known set (AcceptOnlyFromAmong)
    // before this ever runs; an MCP caller sending an invalid string is exactly the case this should
    // surface as a normal ConfigException-style failure rather than an unreachable-code throw, so it
    // is not marked unreachable the way RunCommand's own copy was.
    private static PermissionLevel RequirePermissionLevel(string value) =>
        PermissionLevelParser.TryParse(value, out PermissionLevel level)
            ? level
            : throw new ConfigException($"unknown permission '{value}'");
}
