using System.Text.Json;
using Claustrum.Casts;
using Claustrum.Cli;
using Claustrum.Core.Config;
using Claustrum.Core.Git;
using Claustrum.Core.IO;
using Claustrum.Core.Jobs;
using Claustrum.Core.Json;
using Claustrum.Core.Model;
using Claustrum.Delegation;
using Claustrum.Live;

namespace Claustrum.Coordination;

// docs/PLAN.md §D3's spawned architect: one `claustrum run architect` with the cast injected into
// its system body and the job tree handed to its children. Everything specific to `coordinate` lives
// here rather than as a branch inside DelegateEngine — the engine stays the one pipeline `run` and
// `delegate` already share (NOTES.md "coordinate: a spawned architect is a job run with the cast
// injected and the tree handed down"). Two steps: PlanAsync before the job exists, RunAsync around
// the delegation, which is where the coordinator's own cost reaches its tree's ledger (issue #21).
public static class CoordinateEngine
{
    /// <summary>
    /// Everything that can be decided — and refused — with no job on disk: the task source, the cast
    /// (loaded once, then resolved once for the architect), whether the architect gets its own worktree
    /// and what that worktree needs committed (#74), the `gh` import and the architect's user prompt.
    /// Both front doors call it before any job directory is minted, so a usage error, a missing or
    /// uncommitted cast and a failed `gh` all leave the job store untouched;
    /// <see cref="CoordinatePlan.Prepare()"/> is the second half, and still mints nothing.
    /// </summary>
    public static async Task<CoordinatePlan> PlanAsync(CoordinateRequest request, IIssueSource issues, CancellationToken cancellationToken)
    {
        // #122 item 1: refuse before anything else — no job directory minted yet.
        Config.RequireInitialized(AppServices.Platform, request.Cwd);

        // Flags first, cast second, gh last: a mistyped invocation should name the flags, not the
        // repo state, and the only step that costs a network round trip goes after both. A resume
        // (#124 stage 3b) states no task: the human's answers are the message.
        string? brief = request.Resume is null ? RequireOneTaskSource(request) : null;

        // Runner validates the same thing, but only from inside DelegateEngine.RunAsync — by which
        // point both doors have minted the job directory a refused invocation must not leave behind.
        if (request.Overrides.TimeoutSeconds is <= 0)
            throw new CliUsageException("--timeout must be greater than zero");

        // No gate on Architect.Mode: `host` is what the /claustrum skill reads to decide which path
        // to take, and a human who typed `coordinate` anyway has asked for this one explicitly.
        string castName = request.CastName is { Length: > 0 } named ? named : CastStore.DefaultName;
        Cast cast = request.CastName is { Length: > 0 }
            ? CastStore.Load(request.Cwd, castName)
            : CastStore.TryLoadDefault(request.Cwd)
                ?? throw new CastException("coordinate needs a cast: pass --cast <name> or create .claustrum/casts/default.json");

        // #74: in a repository the architect gets a worktree of its own, never the operator's checkout —
        // and that worktree holds HEAD's files only, which is checked here, before gh and before a mint.
        // Outside one there is nothing to cut a branch from, and it runs in place as before.
        string? gitRoot = GitRootLocator.Find(request.Cwd, AppServices.Platform);
        bool isolated = gitRoot is not null;
        string[] warnings = gitRoot is null ? [] : await ArchitectWorktree.RequireReadyAsync(request.Cwd, gitRoot, castName, cancellationToken);

        string task = request.Resume?.Answers ?? brief ?? IssueImporter.RenderTask(await LoadIssuesAsync(request, issues, cancellationToken));

        // The architect's tier/model/budget precedence, resolved here and kept on the plan: doing it
        // in ToDelegateRequest re-read the cast file *after* the job directory had been minted, so a
        // cast edited or deleted in between threw over a job nothing would ever close (issue #23).
        CastApplicationResult appResult = CastApplication.Resolve(request.Cwd, Cast.ArchitectRole, request.CastName, request.TierFlag, request.Overrides);
        string tier = appResult.Tier;
        ConfigOverrides overrides = appResult.Overrides;
        CastBudget? castBudget = appResult.CastBudget;
        string[] castWarnings = appResult.Warnings;

        string userPrompt = CoordinationBrief.RenderUserPrompt(task, request.Issues, CoordinationBrief.ArchitectCwd(request.Cwd, isolated, request.Resume?.WorktreeOf));
        return new CoordinatePlan(request, cast, castName, userPrompt, tier, overrides, castBudget, isolated, castWarnings, warnings, appResult.Fallback, appResult.FallbackResolved);
    }

    /// <summary>
    /// The request that continues the coordinate job <paramref name="target"/> (#124 stage 3b, `coordinate --resume` and MCP job_answer): its cast and
    /// architect flags as they were, the architect flags typed now winning field by field, its budget tree carried on and its session and
    /// branch resumed with <paramref name="answers"/> as the message. The caller adds what is its own (streaming, the live options).
    /// </summary>
    internal static CoordinateRequest ResumeRequest(AnswerTarget target, string answers, string? tierFlag, ConfigOverrides flags, int diffCapBytes)
    {
        if (target.Request.Coordinate is not { } origin || target.Result.SessionId is not { Length: > 0 } session)
            throw new CliUsageException($"job '{target.JobId}' is not a coordinate job with a session to resume");

        ConfigOverrides overrides = origin.Overrides with
        {
            Model = flags.Model ?? origin.Overrides.Model,
            BudgetUsd = flags.BudgetUsd ?? origin.Overrides.BudgetUsd,
            TimeoutSeconds = flags.TimeoutSeconds ?? origin.Overrides.TimeoutSeconds,
        };

        return new CoordinateRequest(
            Cwd: target.Request.Cwd,
            CastName: origin.CastName,
            Issues: [],
            Brief: null,
            TierFlag: tierFlag ?? origin.TierFlag,
            Overrides: overrides,
            Stream: false,
            DiffCapBytes: diffCapBytes,
            Resume: new CoordinateResume(
                target.JobId, origin.TreeId ?? target.JobId, session, target.Result.Branch, answers, JobAnswering.HomeOf(target.Result.Worktree), JobAnswering.PinOf(target)));
    }

    /// <summary>
    /// The architect's run, plus what surrounds it: this process recorded as the job's owner before the architect starts (the detached
    /// children of its tree watch it, #124 stage 2 review F1), the children still running settled when it ends, and its own cost written
    /// to the ledger of the tree it handed down (issue #21). Both front doors go through here — the MCP one
    /// as the JobManager callback — so the coordinator is accounted whichever door started it.
    /// </summary>
    public static async Task<RunResult> RunAsync(CoordinatePlan plan, PreparedDelegation prepared, JobPaths job, CancellationToken cancellationToken)
    {
        RunResult first = await RunJobAsync(plan, prepared, job, cancellationToken);

        // #126: refused before it did anything, the architect is retried on its cast's fallback as a whole new coordinate job — its own
        // tree rooted at its id, owner, settle and ledger entry — not as another dispatch inside this one (NOTES.md "A cast can name a fallback model").
        return await FallbackRetry.RunAsync(prepared, first, CoordinatePlan.PrepareRequest, (retry, retryJob) => RunJobAsync(plan, retry, retryJob, cancellationToken));
    }

    private static async Task<RunResult> RunJobAsync(CoordinatePlan plan, PreparedDelegation prepared, JobPaths job, CancellationToken cancellationToken)
    {
        // F2: a resumed architect takes its parent's one answer before it touches anything the parent's tree holds (its successor marker,
        // the sweep of the tree's running children below): the loser of a double answer must leave the winner's tree alone.
        await DelegateEngine.ClaimAsync(prepared, job);

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        AtomicFile.WriteAllText(job.OwnerJson, JsonSerializer.Serialize(OwnerRecord.ForCurrentProcess(), LiveJsonContext.Default.OwnerRecord));

        // A resumed architect's children join the tree of the job it continues (#124 stage 3b), whose own receipt is long written: its hosts
        // would read that tree as ended, so the continued job points at this one as the tree's live root before any child exists.
        string treeId = plan.ContinuedTree ?? job.Id;
        if (plan.Request.Resume is { } resumed && JobDirectory.Open(AppServices.Platform, resumed.JobId) is { } continued)
            AtomicFile.WriteAllText(continued.SuccessorMarker, job.Id);

        // Whatever ends the architect, a throw included, its detached children must not outlive it. Runner wrote result.json
        // before this ran, so a settle that cancelled anything rewrites it: `jobs show` and MCP job_result read the disk.
        string[] settled;
        RunResult? ended = null;
        RunResult result;
        try
        {
            ended = result = await DelegateEngine.RunOnceAsync(plan.BindUserPrompt(prepared, job.Id), job, cancellationToken);
        }
        finally
        {
            settled = TreeSettler.Settle(treeId, cancelled: ended is null or { Status: RunStatus.Cancelled });
        }

        if (settled.Length > 0)
        {
            result = result with { Warnings = [.. result.Warnings, .. settled] };
            AtomicFile.WriteAllText(job.ResultJson, JsonSerializer.Serialize(result, ClaustrumJsonContext.Default.RunResult));
        }

        // Only a capped cast has a ledger at all (DelegateEngine builds no JobTreeBudget without a
        // cap, so its children write no entry either). The architect is deliberately not a *member*
        // of its own tree — nothing reserved its cap, and nothing would ever close an entry for it —
        // so the entry is written here, finished, once the run is over: `jobs budget <tree>` then
        // totals the whole tree instead of only the children (NOTES.md "M4 follow-ups…").
        if (plan.Cast.BudgetUsd is null)
            return result;

        // A run that never spawned a process is not a $0 row, it is no row: RecordFinishedAsync
        // creates the tree's ledger directory, and an empty-but-present one would deny
        // CoordinateCommand its "no ledger directory ⇒ no child ever ran" reading (review finding).
        if (NeverRan(result))
            return result;

        try
        {
            // ChargeAsync's rule, mirrored: the reported cost, or the granted cap when the backend
            // ran and reported none (cursor and copilot never do).
            decimal? cost = result.CostUsd ?? prepared.BudgetUsd;
            await BudgetLedger.RecordFinishedAsync(
                AppServices.Platform, treeId, job.Id, prepared.Request.Role, prepared.BudgetUsd, cost, startedAt);

            return result;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The run has finished and its result.json is already written; a ledger that cannot be
            // reached must not turn it into a failure (the same three exceptions every other ledger
            // caller swallows). ⚠ The warning rides the returned result only — result.json on disk was
            // written by Runner before this ran, and is not rewritten.
            return result with
            {
                Warnings = [.. result.Warnings, $"budget ledger for tree '{treeId}' not updated with the architect's own cost: {ex.Message}"],
            };
        }
    }

    // Runner's "nothing ran" shapes, read back off the result: the two statuses that exist only
    // without a process, plus the pre-spawn failure — which is a plain Failed, and tells itself apart
    // by hardcoding exit -1 *and* a zero duration, where a killed process reports a real elapsed time
    // next to its own -1 (Windows). Same notion Runner.ChargeAsync gets handed as `ran`.
    private static bool NeverRan(RunResult result) =>
        result.Status is RunStatus.BackendMissing or RunStatus.BudgetExceeded
        || (result.ExitCode == -1 && result.DurationSeconds == 0);

    // The brief text, or null when --issues carries the task — and a CliUsageException when both or
    // neither do.
    private static string? RequireOneTaskSource(CoordinateRequest request)
    {
        string? brief = string.IsNullOrWhiteSpace(request.Brief) ? null : request.Brief;
        if (request.Issues.Length > 0 && brief is not null)
            throw new CliUsageException("use either --issues or --brief/--brief-file, not both");
        if (request.Issues.Length == 0 && brief is null)
            throw new CliUsageException("coordinate needs a task: pass --issues <n,m> or --brief/--brief-file");

        return brief;
    }

    // Serial, in the order given: `gh` talks to github.com, and the brief's `## Task` reads in the
    // order the human named the issues.
    private static async Task<List<GhIssue>> LoadIssuesAsync(CoordinateRequest request, IIssueSource issues, CancellationToken cancellationToken)
    {
        List<GhIssue> loaded = [];
        foreach (int number in request.Issues)
            loaded.Add(await issues.ViewAsync(request.Cwd, number, cancellationToken));

        return loaded;
    }
}
