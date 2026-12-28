using System.ComponentModel;
using System.Text.Json;
using Claustrum.Casts;
using Claustrum.Coordination;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Json;
using Claustrum.Core.Model;
using Claustrum.Delegation;
using Claustrum.Live;
using Claustrum.Mcp.Json;
using Claustrum.Roles.Model;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Claustrum.Mcp;

// docs/PLAN.md §A6 + §D5's `coordinate`: the MCP tools, thin adapters over the same DelegateEngine/
// CoordinateEngine/JobManager/RoleLibrary/BackendRegistry/CastStore the CLI uses — no logic lives
// here that the CLI does not already exercise. Every tool returns a pre-serialized JSON string.
[McpServerToolType]
public sealed class ClaustrumTools
{
    // §A2: 200 KB on the CLI door, 64 KB on MCP.
    private const int McpDiffCapBytes = 64 * 1024;

    // #63, shared by delegate and delegate_async: the same words as `run --branch`, plus what comes back.
    private const string BranchDescription =
        "Run isolated in a new worktree checked out on this existing branch, e.g. claustrum/<job> to continue a reviewed " +
        "builder's work. The result's worktree and branch name it, and commit is the branch tip the run left.";

    [McpServerTool(Name = "delegate")]
    [Description(
        "Delegate a task to a Claustrum role, blocking until it finishes, and return the parsed RunResult " +
        "(status, changed_files, diff, report). Permission levels: 'readonly' (read-only tools only — the " +
        "default for a blind role like code-reviewer), 'edit' (edit, no shell), 'edit+shell' (edit + shell — " +
        "builder/tester's default), 'full' (dangerously skips all permission checks — use only when you mean " +
        "it). A role with blind:true (see list_roles) must be briefed with only the task as stated and how to " +
        "get the diff — never rationale, a plan, or a pasted claustrum-report block; the runner refuses such a " +
        "brief outright (docs/PLAN.md §B3 blind gate). Nobody can reply to the role while " +
        "this call is blocked, so when it needs an answer it stops with status 'needs_input' and its questions in the result: ask the user, never answer for them " +
        "nor with the role's own recommendation, and continue it with job_answer. Use delegate_async when a question may come up. " +
        "When the cast names a fallback for the role and the model's provider refuses the request before the role did anything (out of credits, a rejected key, " +
        "an unknown model, no connection), the run is retried once on the fallback: the result is the retry's, fallback_of names the failed job and warnings say why. " +
        "Status 'success_with_issues' means the run finished but its environment refused it something — a path outside its directory, a missing tool, " +
        "a failed login, plan mode, a red test gate or a blocker its report names: environment_issues ([{kind, what, where, count, first}], also on any other " +
        "status) says what and where. Such a result is not clean: stop and tell the user what the job could not reach before using its verdict.")]
    public static Task<string> DelegateAsync(
        [Description("Role name, e.g. builder, code-reviewer, tester (see list_roles).")] string role,
        [Description("The brief: markdown with H2 sections ## Task/## Scope/## Must still work/## Diff (docs/PLAN.md §B3).")] string brief,
        [Description("Working directory (default: the server's own cwd).")] string? cwd = null,
        string? backend = null,
        string? model = null,
        string? effort = null,
        [Description("Role tier: high (default), xhigh, or max.")] string? tier = null,
        [Description("readonly | edit | edit+shell | full — see the tool description.")] string? permission = null,
        string[]? deny = null,
        decimal? budgetUsd = null,
        [Description("Timeout in seconds (default: unset, so the config layers' defaults.timeout_seconds decides, falling back to 1800).")] int? timeoutSeconds = null,
        string? resumeSession = null,
        string[]? files = null,
        [Description("Cast name to source model/tier defaults from (default: .claustrum/casts/default.json if present).")] string? cast = null,
        [Description(BranchDescription)] string? branch = null,
        bool includeRaw = false,
        CancellationToken cancellationToken = default) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            DelegateRequest request = BuildRequest(role, brief, cwd, backend, model, effort, tier, permission, deny, budgetUsd, timeoutSeconds, resumeSession, files, cast, branch, replyTimeoutSeconds: 0);
            RunResult result = await MachineryRefusedException.AsReceiptAsync(DelegateEngine.RunAsync(request, cancellationToken));
            RunResult output = includeRaw ? result : result with { Raw = null };

            return JsonSerializer.Serialize(output, ClaustrumJsonContext.Default.RunResult);
        });

    [McpServerTool(Name = "delegate_async")]
    [Description(
        "Like delegate, but returns immediately with a job id instead of blocking — for a task expected to run " +
        "longer than the calling host's own tool-call timeout. Only the run is deferred: config, role and model " +
        "resolution happen in this call, so an unknown role, a broken claustrum.json or a tier this role has no " +
        "model for is an error here, with no job created. Poll job_status for progress and job_result for the " +
        "final RunResult once state is 'done'. A role may stop to ask the user something: job_status then " +
        "reports state 'waiting_for_input' and the question; ask the user, never answer for them, and send their answer with job_say. The job's " +
        "clock is paused while it waits, and after 30 minutes without an answer the job stops " +
        "on the question with status 'needs_input', nothing decided: job_answer continues it.")]
    public static string DelegateStart(
        string role, string brief, string? cwd = null, string? backend = null, string? model = null, string? effort = null,
        string? tier = null, string? permission = null, string[]? deny = null, decimal? budgetUsd = null,
        [Description("Timeout in seconds (default: unset, so the config layers' defaults.timeout_seconds decides, falling back to 1800).")] int? timeoutSeconds = null,
        string? resumeSession = null, string[]? files = null, string? cast = null,
        [Description(BranchDescription)] string? branch = null) =>
        McpExceptionBoundary.Guard(() =>
        {
            DelegateRequest request = BuildRequest(role, brief, cwd, backend, model, effort, tier, permission, deny, budgetUsd, timeoutSeconds, resumeSession, files, cast, branch, DelegateEngine.DefaultReplyTimeoutSeconds);
            // Deliberately CancellationToken.None: the job must outlive this tool call's own
            // request, which is what "returns immediately" means — a client cancelling *this* call
            // cannot reach back into an already-started background job.
            (string jobId, string logPath) = AppServices.JobManager.Start(request, CancellationToken.None);

            return JsonSerializer.Serialize(new DelegateAsyncResult(jobId, logPath), McpJsonContext.Default.DelegateAsyncResult);
        });

    [McpServerTool(Name = "coordinate")]
    [Description(
        "Spawn the cast's architect headlessly (docs/PLAN.md §D3) over GitHub issues or a brief: it reads the " +
        "cast, writes the briefs and delegates builders/reviewers/tester itself. Async by nature — returns " +
        "{job_id, log_path, warnings} immediately, progress via job_status (state, elapsed seconds and the architect's " +
        "last output line), the architect's RunResult via job_result once state is 'done'. The returned job_id " +
        "is also the budget tree id: every child the architect spawns is accounted against this cast's " +
        "budget_usd and inspectable with `claustrum jobs budget <job_id>`. Pass exactly one of issues or brief. " +
        "Needs `gh` on PATH for issues (see the doctor tool). In a git repository the architect works in its own " +
        "worktree on branch claustrum/<job_id>, never in cwd's checkout: cwd must be the repository root, the cast, " +
        "claustrum.json and .claustrum/roles committed, a .mcp.json/opencode.json committed or git-ignored, and `claustrum init`'s " +
        ".claustrum/ ignore rules in a committed .gitignore — this call refuses otherwise, naming what to fix. warnings names " +
        "what the worktree gets as HEAD has it instead (a committed .mcp.json/opencode.json with a local edit). The architect " +
        "answers its children's questions itself when the brief, the code or its design already settles them; otherwise it stops and asks you: job_status then reports state " +
        "'waiting_for_input' and the question (which child asked, if one did) — ask the user, never answer for them, and send their answer with job_say. After " +
        "30 minutes without an answer it stops on the question with 'needs_input', nothing decided: job_answer continues it. Its children still running " +
        "are then cancelled (warnings names them); one waiting on a question of its own keeps it, for jobs answer.")]
    public static Task<string> CoordinateAsync(
        [Description("GitHub issue numbers to import as the task, e.g. [12, 13].")] int[]? issues = null,
        [Description("Task text, instead of issues.")] string? brief = null,
        [Description("Working directory (default: the server's own cwd).")] string? cwd = null,
        [Description("Cast name (default: .claustrum/casts/default.json).")] string? cast = null,
        [Description("Architect tier: high (default), xhigh, or max.")] string? tier = null,
        [Description("Architect model override.")] string? model = null,
        [Description("Budget cap in USD for the architect's own run; the cast's budget_usd caps the whole tree.")] decimal? budgetUsd = null,
        [Description("Timeout in seconds (default: unset, so the config layers' defaults.timeout_seconds decides, falling back to 1800).")] int? timeoutSeconds = null,
        CancellationToken cancellationToken = default) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            CoordinateRequest request = BuildCoordinateRequest(issues, brief, cwd, cast, tier, model, budgetUsd, timeoutSeconds);

            // Planned on this call, not inside the job: a usage error, a missing cast or a failed
            // `gh` is then answered here, with its own message, instead of being buried in a
            // job_result nobody knows to ask for — and no job directory is minted for it.
            CoordinatePlan plan = await CoordinateEngine.PlanAsync(request, new GhIssueSource(AppServices.Platform), cancellationToken);

            // Config, role render and model alias too (issue #23): a broken claustrum.json or a tier
            // the architect lacks must be answered on this call, with no job minted for it either.
            PreparedDelegation prepared = plan.Prepare();

            // The job id has to exist before the run does — it is the tree the architect's children
            // join, and DelegateRequest.JobIdToken stands in for it until here — so this takes
            // JobManager's JobPaths-first overload. CancellationToken.None for the same reason
            // delegate_async does: the job outlives this tool call.
            (string jobId, string logPath) = AppServices.JobManager.Start(
                (job, token) => MachineryRefusedException.AsReceiptAsync(CoordinateEngine.RunAsync(plan, prepared, job, token)), CancellationToken.None);

            return JsonSerializer.Serialize(new CoordinateStartResult(jobId, logPath, plan.Warnings), McpJsonContext.Default.CoordinateStartResult);
        });

    [McpServerTool(Name = "job_status")]
    [Description(
        "Check a delegate_async or coordinate job's progress: state (running|waiting_for_input|abandoned|done|failed), elapsed seconds, " +
        "the last captured output line, and question ({seq, text}, null unless state is 'waiting_for_input'). " +
        "'waiting_for_input' means the role asked the user something: ask them with your question tool, never answer for them, and " +
        "send their answer with job_say. 'abandoned' means the claustrum process running the job is gone and left no result: " +
        "nobody will answer it. 'failed' means the job threw after it was started instead of finishing with a " +
        "RunResult (e.g. a blind-gate rejection) — call job_result for the underlying error. State 'unknown' " +
        "means no such job id. A 'done' job also reports status (its RunResult's) and, when status is 'needs_input' — the role stopped " +
        "because it could not ask live — its questions ([{key, prompt, options, allow_free_form}]): ask the user and continue it with job_answer. " +
        "retried_as is set when the cast's fallback took the job over (the model's provider refused it before it did anything): everything else here is then " +
        "the retry's, job_say to this id reaches it, and retried_as is its own id. A 'done' job's environment_issues lists what its environment refused it; " +
        "with status 'success_with_issues' (or any issue at all) the result is not clean: stop and tell the user before using it.")]
    public static string JobStatus(string jobId)
    {
        JobStatusInfo status = AppServices.JobManager.GetStatus(jobId) ?? new JobStatusInfo("unknown", 0, null);
        return JsonSerializer.Serialize(status, McpJsonContext.Default.JobStatusInfo);
    }

    [McpServerTool(Name = "job_say")]
    [Description(
        "Talk to a live delegate_async or coordinate job: send the user's answer (never your own) to the question job_status shows (state 'waiting_for_input'), or, " +
        "while it runs, send its role a message. Returns {answers_question, state}; an error when the job is " +
        "unknown, not live, done or abandoned (its claustrum process is gone). A blind role (role.json blind:true, e.g. " +
        "code-reviewer, ui-reviewer) never asks and receives no human input: job_say to its job is refused. A job the cast's fallback took " +
        "over is answered through its retry: retried_as in the result is the job that took the message.")]
    public static string JobSay(
        string jobId,
        [Description("The answer or message.")] string text) =>
        McpExceptionBoundary.Guard(() =>
        {
            LiveJob job = LiveJob.Find(jobId) ?? throw new McpException($"job '{jobId}' not found");

            // #126: a job its cast's fallback took over is the retry's to answer; the result names the job that took the message.
            LiveJob current = job.Current;
            SayResult said = current.Say(text);
            return JsonSerializer.Serialize(current == job ? said : said with { RetriedAs = current.Id }, McpJsonContext.Default.SayResult);
        });

    [McpServerTool(Name = "job_answer")]
    [Description(
        "Continue a finished job whose status is 'needs_input' (job_status or job_result shows its questions): nobody could reply to the " +
        "role, so it stopped on its question. The answers are the user's, never yours. Resumes its backend session as a NEW job linked to it, with the answers as the message, and returns at once " +
        "{job_id, parent_job_id, log_path, warnings}; poll job_status and job_result on the new id as for delegate_async. Give exactly one of answers " +
        "(a map from each question's key to the answer) or text (a free-text reply). A coordinate job's architect is resumed on its branch, under the " +
        "same cast and budget tree. An error when the job is unknown, not finished, did not stop with needs_input, runs a blind role (it never asks) " +
        "or ran on a backend that keeps no session (api: start a new run with the answers in its brief). A live job's open question is answered with job_say instead.")]
    public static Task<string> JobAnswerAsync(
        string jobId,
        [Description("Question key -> answer, for the questions the job asked.")] Dictionary<string, string>? answers = null,
        [Description("A free-text reply, instead of answers.")] string? text = null,
        CancellationToken cancellationToken = default) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            bool coordinate = LiveJob.Find(jobId)?.ReadResume()?.Coordinate is not null;
            AnswerTarget target = JobAnswering.Open(jobId, coordinate);
            string brief = JobAnswering.Compose(target.Result, answers, text);

            if (!coordinate)
            {
                DelegateRequest request = JobAnswering.Continue(target, brief) with { Live = true, ReplyTimeoutSeconds = DelegateEngine.DefaultReplyTimeoutSeconds };
                (string resumedId, string resumedLog) = AppServices.JobManager.Start(request, CancellationToken.None);
                return JsonSerializer.Serialize(new JobAnswerResult(resumedId, jobId, resumedLog, []), McpJsonContext.Default.JobAnswerResult);
            }

            // The architect, as `coordinate` starts it over MCP: planned on this call so a refusal is answered here, then run as a background job.
            CoordinateRequest resume = CoordinateEngine.ResumeRequest(target, brief, tierFlag: null, new ConfigOverrides(), McpDiffCapBytes) with
            {
                Stream = true,
                Live = true,
                ReplyTimeoutSeconds = DelegateEngine.DefaultReplyTimeoutSeconds,
            };
            CoordinatePlan plan = await CoordinateEngine.PlanAsync(resume, new GhIssueSource(AppServices.Platform), cancellationToken);
            PreparedDelegation prepared = plan.Prepare();
            (string architectId, string architectLog) = AppServices.JobManager.Start(
                (job, token) => MachineryRefusedException.AsReceiptAsync(CoordinateEngine.RunAsync(plan, prepared, job, token)), CancellationToken.None);

            return JsonSerializer.Serialize(new JobAnswerResult(architectId, jobId, architectLog, plan.Warnings), McpJsonContext.Default.JobAnswerResult);
        });

    [McpServerTool(Name = "job_result")]
    [Description("Get a delegate_async job's RunResult once it has finished. Throws if the job id is unknown or has not finished yet (call job_status first if unsure), or rethrows the job's own exception if it failed before producing a RunResult.")]
    public static Task<string> JobResultAsync(string jobId) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            RunResult result = await AppServices.JobManager.GetResultAsync(jobId)
                ?? throw new McpException($"job '{jobId}' not found or not finished yet — check job_status first");

            return JsonSerializer.Serialize(result, ClaustrumJsonContext.Default.RunResult);
        });

    // #124 stage 2: the architect runs live with a reply window, so its escalations show in job_status and job_say answers them
    // (the children it spawns are tree members, whose questions it answers first). Internal so a test reads the options it sets.
    internal static CoordinateRequest BuildCoordinateRequest(
        int[]? issues, string? brief, string? cwd, string? cast, string? tier, string? model, decimal? budgetUsd, int? timeoutSeconds) => new(
        Cwd: cwd is { Length: > 0 } ? Path.GetFullPath(cwd) : Environment.CurrentDirectory,
        CastName: cast,
        Issues: issues ?? [],
        Brief: brief,
        TierFlag: tier,
        Overrides: new ConfigOverrides(Model: model, BudgetUsd: budgetUsd, TimeoutSeconds: timeoutSeconds),
        // Streaming with no OnStreamLine: nothing echoes it anywhere, but ProcessRunner logs
        // every line as it arrives, so job_status has a last line to relay for the whole run
        // instead of an empty stdout.log until exit (claude's Parse auto-detects the JSONL).
        Stream: true,
        StreamRaw: false,
        DiffCapBytes: McpDiffCapBytes,
        Live: true,
        ReplyTimeoutSeconds: DelegateEngine.DefaultReplyTimeoutSeconds);

    internal static DelegateRequest BuildRequest(
        string role, string brief, string? cwd, string? backend, string? model, string? effort, string? tier,
        string? permission, string[]? deny, decimal? budgetUsd, int? timeoutSeconds, string? resumeSession, string[]? files, string? cast,
        string? branch, int replyTimeoutSeconds)
    {
        string resolvedCwd = cwd is { Length: > 0 } ? Path.GetFullPath(cwd) : Environment.CurrentDirectory;
        ConfigOverrides overrides = new(Backend: backend, Model: model, Effort: effort, Permission: permission, Deny: deny, BudgetUsd: budgetUsd, TimeoutSeconds: timeoutSeconds);
        CastApplicationResult appResult = CastApplication.Resolve(resolvedCwd, role, cast, tier, overrides);
        string resolvedTier = appResult.Tier;
        ConfigOverrides resolvedOverrides = appResult.Overrides;
        CastBudget? castBudget = appResult.CastBudget;
        int? maxParallel = appResult.MaxParallel;
        string? resolvedCastName = appResult.CastName;
        string[] castWarnings = appResult.Warnings;

        return new DelegateRequest(
            Role: role,
            Brief: brief,
            Cwd: resolvedCwd,
            Tier: resolvedTier,
            Overrides: resolvedOverrides,
            ResumeSession: resumeSession,
            AttachFiles: files ?? [],
            Env: [],
            Stream: false,
            StreamRaw: false,
            DiffCapBytes: McpDiffCapBytes,
            CastBudget: castBudget,
            MaxParallel: maxParallel,
            CastName: resolvedCastName,
            Branch: branch is { Length: > 0 } ? branch : null,
            AttachmentsMustBeRegular: true,
            PreRunWarnings: castWarnings,
            // #124: always live; whether anyone can answer is the reply timeout (0 for the blocked `delegate`).
            Live: true,
            ReplyTimeoutSeconds: replyTimeoutSeconds,
            Fallback: appResult.Fallback,
            FallbackResolved: appResult.FallbackResolved);
    }

    [McpServerTool(Name = "list_roles")]
    [Description("List every role in the embedded role library, with its description, blind flag, and supported harnesses.")]
    public static string ListRoles()
    {
        string cwd = Environment.CurrentDirectory;
        RoleSummary[] summaries = [.. AppServices.RoleLibrary.ListRoles().Select(role =>
        {
            RoleDefinition definition = AppServices.RoleLibrary.LoadRole(role, cwd).Definition;
            return new RoleSummary(definition.Name, definition.Description, definition.Blind, definition.Harnesses);
        })];

        return JsonSerializer.Serialize(summaries, McpJsonContext.Default.RoleSummaryArray);
    }

    [McpServerTool(Name = "list_backends")]
    [Description("List the names of every registered backend (only 'claude' exists until M3).")]
    public static string ListBackends()
    {
        string[] names = [.. AppServices.Backends.All.Select(backend => backend.Name)];
        return JsonSerializer.Serialize(names, McpJsonContext.Default.StringArray);
    }

    [McpServerTool(Name = "doctor")]
    [Description("Check every registered backend's availability (found on PATH, version) so the caller can choose a backend deliberately before delegating.")]
    public static Task<string> DoctorAsync(CancellationToken cancellationToken) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            Config config = Config.Load(AppServices.Platform, Environment.CurrentDirectory);
            List<BackendDoctorEntry> entries = [];
            foreach (IBackend backend in AppServices.Backends.All)
            {
                BackendConfig? backendConfig = config.Merged.Backends?.GetValueOrDefault(backend.Name);
                Doctor doctor = await backend.DetectAsync(backendConfig, cancellationToken);
                entries.Add(new BackendDoctorEntry(backend.Name, doctor.Found, doctor.Path, doctor.Version, doctor.Problems, doctor.Advisories));
            }

            return JsonSerializer.Serialize(new DoctorReport([.. entries]), McpJsonContext.Default.DoctorReport);
        });

    [McpServerTool(Name = "cast_questions")]
    [Description("Get the cast questionnaire (docs/PLAN.md §D2): one question per role in the library plus budget, with live options filtered to backends actually found on this machine.")]
    public static Task<string> CastQuestionsAsync(CancellationToken cancellationToken) =>
        McpExceptionBoundary.GuardAsync(async () =>
        {
            string cwd = Environment.CurrentDirectory;
            Config.RequireInitialized(AppServices.Platform, cwd);
            Config config = Config.Load(AppServices.Platform, cwd);
            CastQuestionnaireResult result = await CastQuestionnaire.BuildAsync(AppServices.RoleLibrary, AppServices.Backends, config, cwd, cancellationToken);

            return JsonSerializer.Serialize(result, CastJsonContext.Default.CastQuestionnaireResult);
        });

    [McpServerTool(Name = "cast_create")]
    [Description("Create a cast from answered cast_questions (docs/PLAN.md §D1/§D2): answers keys must match each question's key ('architect', 'builder', 'code-reviewer', ..., 'budget'); a role's value may be 'not needed', and budget may be 'no cap'. An answer that puts a role on a harness its role.json does not list (the demo-author and ui-reviewer run on claude and opencode) is refused.")]
    public static string CastCreate(
        [Description("Question key -> answer.")] Dictionary<string, string> answers,
        [Description("Cast name (default: 'default', which run/delegate use automatically when no --cast/cast is given).")] string name = "default") =>
        McpExceptionBoundary.Guard(() =>
        {
            string cwd = Environment.CurrentDirectory;
            Config.RequireInitialized(AppServices.Platform, cwd);
            Config config = Config.Load(AppServices.Platform, cwd);
            Cast cast = CastBuilder.WithResolved(
                CastBuilder.FromAnswers(name, AppServices.RoleLibrary.Version, AppServices.RoleLibrary.ListRoles(), answers), config);
            CastHarnessCheck.Require(cast, AppServices.RoleLibrary, AppServices.Backends, config, cwd);
            CastStore.Save(cwd, cast);

            // #121: also print per-role lines and builtin warnings to the MCP server's stderr
            // (which the host may surface as text, as the JSON returned here carries `resolved`).
            (string[] lines, string[] warnings) = CastModelLines.ForCast(cast, config);
            foreach (string line in lines)
                Console.Error.WriteLine(line);
            foreach (string warning in warnings)
                Console.Error.WriteLine($"warning: {warning}");

            return JsonSerializer.Serialize(cast, CastJsonContext.Default.Cast);
        });

    [McpServerTool(Name = "cast_list")]
    [Description("List the names of every cast saved under .claustrum/casts/ in the current working directory.")]
    public static string CastList() =>
        McpExceptionBoundary.Guard(() => JsonSerializer.Serialize(CastStore.ListNames(Environment.CurrentDirectory), McpJsonContext.Default.StringArray));
}
