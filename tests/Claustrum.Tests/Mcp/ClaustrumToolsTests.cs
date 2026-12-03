using System.Diagnostics;
using System.Text.Json;
using Claustrum.Casts;
using Claustrum.Core.Jobs;
using Claustrum.Core.Json;
using Claustrum.Core.Model;
using Claustrum.Delegation;
using Claustrum.Mcp;
using Claustrum.Tests.Testing;
using ModelContextProtocol;

namespace Claustrum.Tests.Mcp;

// ClaustrumTools methods are plain static C# methods (the [McpServerTool]/[McpServerToolType]
// attributes only matter to the MCP host, verified separately by publishing+probing the real server —
// see NOTES.md), so they are testable directly without a transport. AppServicesHomeFixture (the
// "AppServices home" collection) keeps every job these tools start out of the real ~/.claustrum/jobs.
[Collection(AppServicesHomeCollectionDefinition.Name)]
public sealed class ClaustrumToolsTests(AppServicesHomeFixture fixture) : IDisposable
{
    // Reset on every test regardless of whether it set one — the fixture's HomeRedirectPlatform is
    // one instance shared by every class in this collection (AppServicesHomeFixture's own doc
    // comment), so a tree id left behind here would leak into DelegateEngineTests/JobManagerTests.
    public void Dispose() => fixture.Platform.Environment["CLAUSTRUM_PARENT_JOB"] = null;

    [Fact]
    public void ListRolesReturnsValidJsonNamingEveryLibraryRole()
    {
        string json = ClaustrumTools.ListRoles();

        using JsonDocument document = JsonDocument.Parse(json);
        string[] names = [.. document.RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString()!)];

        Assert.Contains("builder", names);
        Assert.Contains("code-reviewer", names);
        Assert.Contains("tester", names);
    }

    [Fact]
    public void ListRolesMarksCodeReviewerAsBlind()
    {
        string json = ClaustrumTools.ListRoles();

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement codeReviewer = document.RootElement.EnumerateArray().Single(e => e.GetProperty("name").GetString() == "code-reviewer");

        Assert.True(codeReviewer.GetProperty("blind").GetBoolean());
    }

    [Fact]
    public void ListBackendsIncludesClaude()
    {
        string json = ClaustrumTools.ListBackends();

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Contains(document.RootElement.EnumerateArray(), e => e.GetString() == "claude");
    }

    [Fact]
    public void ListBackendsIncludesTheOptInAcpBackend()
    {
        string json = ClaustrumTools.ListBackends();

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(["claude", "claude-console", "api", "opencode", "copilot", "cursor", "codex", "acp-opencode"], document.RootElement.EnumerateArray().Select(entry => entry.GetString()));
    }

    [Fact]
    public async Task DoctorReportsOneEntryPerRegisteredBackendAsync()
    {
        string json = await ClaustrumTools.DoctorAsync(CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement backends = document.RootElement.GetProperty("backends");
        Assert.Equal(8, backends.GetArrayLength());
        Assert.Equal("claude", backends[0].GetProperty("name").GetString());
        Assert.Equal("claude-console", backends[1].GetProperty("name").GetString());
        Assert.Equal("api", backends[2].GetProperty("name").GetString());
        Assert.Equal("opencode", backends[3].GetProperty("name").GetString());
        Assert.Equal("copilot", backends[4].GetProperty("name").GetString());
        Assert.Equal("cursor", backends[5].GetProperty("name").GetString());
        Assert.Equal("codex", backends[6].GetProperty("name").GetString());
        Assert.Equal("acp-opencode", backends[7].GetProperty("name").GetString());
    }

    // Issue #17: BackendDoctorEntry.Advisories mirrors Doctor.Advisories — every entry carries the
    // field, and cursor and codex (both deny lists by prompt only) are the backends with anything in it.
    [Fact]
    public async Task DoctorEveryEntryHasAdvisoriesNonemptyOnlyForCursorAndCodexAsync()
    {
        string json = await ClaustrumTools.DoctorAsync(CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(json);
        foreach (JsonElement entry in document.RootElement.GetProperty("backends").EnumerateArray())
        {
            string name = entry.GetProperty("name").GetString()!;
            JsonElement advisories = entry.GetProperty("advisories");
            Assert.Equal(JsonValueKind.Array, advisories.ValueKind);

            if (name is "cursor" or "codex")
                Assert.NotEmpty(advisories.EnumerateArray());
            else
                Assert.Empty(advisories.EnumerateArray());
        }
    }

    [Fact]
    public async Task CastQuestionsIncludesEveryLibraryRoleAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-cast-").FullName;
        try
        {
            string previous = Environment.CurrentDirectory;
            Environment.CurrentDirectory = cwd;
            try
            {
                string json = await ClaustrumTools.CastQuestionsAsync(CancellationToken.None);

                using JsonDocument document = JsonDocument.Parse(json);
                string[] keys = [.. document.RootElement.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("key").GetString()!)];
                Assert.Contains("builder", keys);
                Assert.Contains("budget", keys);
            }
            finally
            {
                Environment.CurrentDirectory = previous;
            }
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public async Task DelegateAsyncReturnsAParsedRunResultAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-delegate-").FullName;
        try
        {
            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", cancellationToken: CancellationToken.None);

            using JsonDocument document = JsonDocument.Parse(json);
            Assert.Equal("backend_missing", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("builder", document.RootElement.GetProperty("role").GetString());
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // Finding #4: delegate's timeoutSeconds used to default to DelegateEngine.DefaultTimeoutSeconds
    // (a non-null 1800), which always populated ConfigOverrides.TimeoutSeconds and short-circuited
    // DelegateEngine's "flag ?? config ?? 1800" fallback before the config layers were ever
    // consulted. With the parameter now nullable, an unspecified timeout must fall through to a
    // repo's claustrum.json defaults.timeout_seconds exactly like the CLI's --timeout does.
    [Fact]
    public async Task DelegateAsyncWithNoTimeoutFallsThroughToRepoConfigAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-timeout-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(cwd, ".git"));
            File.WriteAllText(Path.Combine(cwd, "claustrum.json"), /*lang=json,strict*/ """{"defaults":{"timeout_seconds":5400}}""");

            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", cancellationToken: CancellationToken.None);
            using JsonDocument document = JsonDocument.Parse(json);
            string jobId = document.RootElement.GetProperty("job_id").GetString()!;

            string requestPath = Path.Combine(JobDirectory.ResolveRoot(AppServices.Platform), jobId, "request.json");
            RunRequest request = JsonSerializer.Deserialize(File.ReadAllText(requestPath), ClaustrumJsonContext.Default.RunRequest)!;

            Assert.Equal(TimeSpan.FromSeconds(5400), request.Timeout);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // delegate_async carried the identical non-nullable `int timeoutSeconds = 1800` parameter as
    // delegate, and finding #4's fix changed both — but only delegate's half was pinned.
    [Fact]
    public async Task DelegateStartWithNoTimeoutAlsoFallsThroughToRepoConfigAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-timeout-async-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(cwd, ".git"));
            File.WriteAllText(Path.Combine(cwd, "claustrum.json"), /*lang=json,strict*/ """{"defaults":{"timeout_seconds":5400}}""");

            string startJson = ClaustrumTools.DelegateStart(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent");
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString()!;
            await ClaustrumTools.JobResultAsync(jobId);

            string requestPath = Path.Combine(JobDirectory.ResolveRoot(AppServices.Platform), jobId, "request.json");
            RunRequest request = JsonSerializer.Deserialize(File.ReadAllText(requestPath), ClaustrumJsonContext.Default.RunRequest)!;

            Assert.Equal(TimeSpan.FromSeconds(5400), request.Timeout);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // The boundary's synchronous half (McpExceptionBoundary.Guard) had no test that made it convert
    // anything: delegate_async deliberately does not throw for a bad role, and cast_create was only
    // ever called with valid answers. An unparsable budget is a CastException raised inside Guard.
    [Fact]
    public void CastCreateWithAnUnparsableBudgetThrowsMcpExceptionWithTheRealMessage()
    {
        McpException exception = Assert.Throws<McpException>(
            () => ClaustrumTools.CastCreate(new Dictionary<string, string> { ["budget"] = "lots" }));

        Assert.Contains("lots", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DelegateAsyncStartThenJobStatusAndJobResultRoundTripAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-delegate-async-").FullName;
        try
        {
            string startJson = ClaustrumTools.DelegateStart(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent");
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString()!;
            Assert.NotEmpty(jobId);

            string resultJson = await ClaustrumTools.JobResultAsync(jobId);
            using JsonDocument result = JsonDocument.Parse(resultJson);
            Assert.Equal("backend_missing", result.RootElement.GetProperty("status").GetString());

            string statusJson = ClaustrumTools.JobStatus(jobId);
            using JsonDocument status = JsonDocument.Parse(statusJson);
            Assert.Equal("done", status.RootElement.GetProperty("state").GetString());
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public void JobStatusForAnUnknownJobIdReportsUnknown()
    {
        string json = ClaustrumTools.JobStatus("does-not-exist-" + Guid.NewGuid());

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal("unknown", document.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task JobResultForAnUnknownJobIdThrowsAsync()
    {
        await Assert.ThrowsAsync<McpException>(() => ClaustrumTools.JobResultAsync("does-not-exist-" + Guid.NewGuid()));
    }

    // McpExceptionBoundary (2026-09-14): before this fix, an unknown role or a blind-gate violation
    // both escaped as the MCP SDK's own generic "An error occurred invoking 'delegate'", with the
    // real message only in the server's stderr log. RoleRenderException/BlindGateException must now
    // surface as an McpException carrying that real message instead.
    [Fact]
    public async Task DelegateAsyncWithUnknownRoleThrowsMcpExceptionWithTheRealMessageAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-badrole-").FullName;
        try
        {
            McpException exception = await Assert.ThrowsAsync<McpException>(
                () => ClaustrumTools.DelegateAsync(role: "no-such-role", brief: "hi", cwd: cwd, cancellationToken: CancellationToken.None));

            Assert.Contains("no-such-role", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public async Task DelegateAsyncWithBlindGateViolationThrowsMcpExceptionAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-blindgate-").FullName;
        try
        {
            McpException exception = await Assert.ThrowsAsync<McpException>(
                () => ClaustrumTools.DelegateAsync(role: "code-reviewer", brief: "## Plan\nstep 1", cwd: cwd, cancellationToken: CancellationToken.None));

            Assert.Contains("blind", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // issue #23: JobManager.Start now calls DelegateEngine.Prepare (config, tier model class,
    // backend, RoleRenderer.Render) BEFORE JobDirectory.Create, so an unknown role is this call's
    // own synchronous error — not a faulted background task discovered later via job_result — and no
    // job directory is minted for it. Supersedes the pre-#23 assumption that DelegateStart never
    // throws for a bad role.
    [Fact]
    public void DelegateStartWithUnknownRoleThrowsMcpExceptionOnTheCallAndStartsNoJob()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-badrole-async-").FullName;
        try
        {
            string jobsRoot = JobDirectory.ResolveRoot(fixture.Platform);
            int before = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;

            McpException exception = Assert.Throws<McpException>(
                () => ClaustrumTools.DelegateStart(role: "no-such-role", brief: "hi", cwd: cwd));

            Assert.Contains("no-such-role", exception.Message, StringComparison.Ordinal);
            int after = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;
            Assert.Equal(before, after);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // Prepare only resolves config/role/model — the blind gate reads the brief's own content, which
    // it cannot see until Runner actually runs the job, so a blind-role brief carrying rationale
    // still starts a job (Prepare succeeds) and still fails, just asynchronously: the background
    // Task<RunResult> faults inside Runner.RunCoreAsync before any result.json exists, and
    // job_status reports it as "failed" rather than "done".
    [Fact]
    public async Task DelegateStartWithBlindGateViolationStillFailsAsynchronouslyViaJobStatusAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-blindgate-async-").FullName;
        try
        {
            string startJson = ClaustrumTools.DelegateStart(role: "code-reviewer", brief: "## Plan\nstep 1", cwd: cwd);
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString()!;

            JobStatusInfo? status = await PollUntilDoneAsync(jobId);
            Assert.Equal("failed", status?.State);

            McpException exception = await Assert.ThrowsAsync<McpException>(() => ClaustrumTools.JobResultAsync(jobId));
            Assert.Contains("blind", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public void CastCreateThenCastListRoundTrips()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-cast-").FullName;
        string previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = cwd;
        try
        {
            string createJson = ClaustrumTools.CastCreate(new Dictionary<string, string> { ["builder"] = "fast" });
            using JsonDocument created = JsonDocument.Parse(createJson);
            Assert.Equal("default", created.RootElement.GetProperty("name").GetString());

            string listJson = ClaustrumTools.CastList();
            using JsonDocument list = JsonDocument.Parse(listJson);
            Assert.Contains(list.RootElement.EnumerateArray(), e => e.GetString() == "default");
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(cwd, recursive: true);
        }
    }

    // §D4/NOTES.md "Nothing was needed for MCP": RunStatus already serializes snake_case, so delegate
    // returns "status":"budget_exceeded" from the same DelegateEngine the CLI uses — no exception, no
    // McpException, just a normal RunResult document.
    [Fact]
    public async Task DelegateOnAnExhaustedTreeReturnsBudgetExceededJsonWithoutThrowingAsync()
    {
        string treeId = $"tree-{Guid.NewGuid():N}";
        fixture.Platform.Environment["CLAUSTRUM_PARENT_JOB"] = treeId;
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-budget-").FullName;
        try
        {
            SeedExhaustedLedger(treeId);

            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", cancellationToken: CancellationToken.None);

            using JsonDocument document = JsonDocument.Parse(json);
            Assert.Equal("budget_exceeded", document.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public async Task DelegateAsyncStartThenJobResultOnAnExhaustedTreeReturnsBudgetExceededJsonWithoutThrowingAsync()
    {
        string treeId = $"tree-{Guid.NewGuid():N}";
        fixture.Platform.Environment["CLAUSTRUM_PARENT_JOB"] = treeId;
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-budget-async-").FullName;
        try
        {
            SeedExhaustedLedger(treeId);

            string startJson = ClaustrumTools.DelegateStart(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent");
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString()!;

            string resultJson = await ClaustrumTools.JobResultAsync(jobId);
            using JsonDocument result = JsonDocument.Parse(resultJson);
            Assert.Equal("budget_exceeded", result.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // coordinate plans before it starts anything (CoordinateEngine.PlanAsync), so a usage error must
    // surface through McpExceptionBoundary exactly like a domain exception from any other tool, and no
    // job directory is ever created for it — mirrored at the CLI door by CoordinateEndToEndTests'
    // sibling assertions on <home>/jobs.
    [Fact]
    public async Task CoordinateWithNeitherIssuesNorBriefThrowsMcpExceptionAndStartsNoJobAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-coordinate-neither-").FullName;
        try
        {
            string jobsRoot = JobDirectory.ResolveRoot(fixture.Platform);
            int before = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;

            McpException exception = await Assert.ThrowsAsync<McpException>(
                () => ClaustrumTools.CoordinateAsync(cwd: cwd, cancellationToken: CancellationToken.None));

            Assert.Contains("coordinate needs a task", exception.Message, StringComparison.Ordinal);
            int after = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;
            Assert.Equal(before, after);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public async Task CoordinateWithBothIssuesAndBriefThrowsMcpExceptionAndStartsNoJobAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-coordinate-both-").FullName;
        try
        {
            string jobsRoot = JobDirectory.ResolveRoot(fixture.Platform);
            int before = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;

            McpException exception = await Assert.ThrowsAsync<McpException>(
                () => ClaustrumTools.CoordinateAsync(issues: [12], brief: "hi", cwd: cwd, cancellationToken: CancellationToken.None));

            Assert.Contains("not both", exception.Message, StringComparison.Ordinal);
            int after = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;
            Assert.Equal(before, after);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // issue #23: CoordinatePlan.Prepare (config, role, model) runs before JobDirectory.Create — a
    // syntactically broken claustrum.json is this call's own McpException, with no job directory
    // minted for it. claustrum.json is only read from the git root (Config.Load), so this needs a
    // real repo, unlike CoordinateWithNeitherIssuesNorBriefThrowsMcpExceptionAndStartsNoJobAsync. #74: the
    // cast, the ignore rules and the broken file are committed first — the architect's worktree sees committed
    // files only, and an uncommitted setup is refused by that precondition (also naming claustrum.json), which
    // would leave the config refusal this test is about unexercised.
    [Fact]
    public async Task CoordinateWithABrokenConfigThrowsMcpExceptionAndStartsNoJobAsync()
    {
        string cwd = CreateGitRepo("claustrum-mcp-coordinate-badconfig-");
        try
        {
            CastStore.Save(cwd, new Cast("default", "1.0.0", new CastArchitect(CastArchitect.Spawned, Model: "nonexistent:x"), [], null));
            File.WriteAllText(Path.Combine(cwd, "claustrum.json"), "{ not json");
            File.WriteAllText(Path.Combine(cwd, ".gitignore"), IsolatedRepo.MachineryIgnoreRules);
            RunGit(cwd, "add", "-A");
            RunGit(cwd, "commit", "-q", "-m", "setup");
            string jobsRoot = JobDirectory.ResolveRoot(fixture.Platform);
            int before = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;

            McpException exception = await Assert.ThrowsAsync<McpException>(
                () => ClaustrumTools.CoordinateAsync(brief: "hi", cwd: cwd, cancellationToken: CancellationToken.None));

            Assert.Contains("claustrum.json", exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("sees only committed files", exception.Message, StringComparison.Ordinal);
            int after = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;
            Assert.Equal(before, after);
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    // Same issue #23 gate, the delegate_async door: JobManager.Start(DelegateRequest, ct) calls
    // DelegateEngine.Prepare before JobDirectory.Create.
    [Fact]
    public void DelegateStartWithABrokenConfigThrowsMcpExceptionAndStartsNoJob()
    {
        string cwd = CreateGitRepo("claustrum-mcp-delegatestart-badconfig-");
        try
        {
            File.WriteAllText(Path.Combine(cwd, "claustrum.json"), "{ not json");
            string jobsRoot = JobDirectory.ResolveRoot(fixture.Platform);
            int before = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;

            McpException exception = Assert.Throws<McpException>(
                () => ClaustrumTools.DelegateStart(role: "builder", brief: "hi", cwd: cwd));

            Assert.Contains("claustrum.json", exception.Message, StringComparison.Ordinal);
            int after = Directory.Exists(jobsRoot) ? Directory.GetDirectories(jobsRoot).Length : 0;
            Assert.Equal(before, after);
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    // The tool is async by construction (its own [Description]): a cast plus a brief must return the
    // {job_id, log_path} pair at once, and the architect's run — backend "nonexistent" so nothing real
    // spawns — reaches "done" with status backend_missing and a request.json recording Stream: true
    // (CoordinateRequest hardcodes it so job_status always has a last line to relay).
    [Fact]
    public async Task CoordinateWithACastAndBriefReturnsAJobIdThatReachesDoneWithStreamTrueAsync()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-coordinate-ok-").FullName;
        try
        {
            CastStore.Save(cwd, new Cast("default", "1.0.0", new CastArchitect(CastArchitect.Spawned, Model: "nonexistent:x"), [], null));

            string startJson = await ClaustrumTools.CoordinateAsync(brief: "hi", cwd: cwd, cancellationToken: CancellationToken.None);
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString()!;
            Assert.NotEmpty(jobId);
            Assert.Contains("stdout.log", started.RootElement.GetProperty("log_path").GetString());
            Assert.Equal(0, started.RootElement.GetProperty("warnings").GetArrayLength());

            JobStatusInfo? status = await PollUntilDoneAsync(jobId);
            Assert.Equal("done", status?.State);

            RunResult? result = await AppServices.JobManager.GetResultAsync(jobId);
            Assert.Equal(RunStatus.BackendMissing, result?.Status);
            Assert.Equal("architect", result?.Role);

            string requestPath = Path.Combine(JobDirectory.ResolveRoot(fixture.Platform), jobId, "request.json");
            using JsonDocument request = JsonDocument.Parse(File.ReadAllText(requestPath));
            Assert.True(request.RootElement.GetProperty("stream").GetBoolean());

            // #74 G4: this cwd is no git repository, so the architect runs in place, with the appendix that says so.
            Assert.Equal(cwd, request.RootElement.GetProperty("cwd").GetString());
            string systemMd = File.ReadAllText(Path.Combine(JobDirectory.ResolveRoot(fixture.Platform), jobId, "system.md"));
            Assert.Contains($"No git repository at {cwd}: there is no work branch and no worktree isolation", systemMd, StringComparison.Ordinal);
            Assert.Null(result?.Worktree);
            Assert.Null(result?.Branch);
        }
        finally
        {
            Directory.Delete(cwd, recursive: true);
        }
    }

    // review F1: cast_create stores the questionnaire answer `1` as 1 — a cap, since #58 — not as null.
    [Fact]
    public void CastCreateWithTheMaxParallelAnswerOneStoresOneOnTheBuilderEntryAndOnDisk()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-cast-one-").FullName;
        string previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = cwd;
        try
        {
            string createJson = ClaustrumTools.CastCreate(new Dictionary<string, string>
            {
                ["builder"] = "claude:opus",
                [CastQuestionnaire.MaxParallelKey] = "1",
            });

            using JsonDocument created = JsonDocument.Parse(createJson);
            Assert.Equal(1, created.RootElement.GetProperty("roles").GetProperty("builder").GetProperty("max_parallel").GetInt32());
            using JsonDocument onDisk = JsonDocument.Parse(File.ReadAllText(CastStore.PathFor(cwd, "default")));
            Assert.Equal(1, onDisk.RootElement.GetProperty("roles").GetProperty("builder").GetProperty("max_parallel").GetInt32());
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(cwd, recursive: true);
        }
    }

    [Fact]
    public void CastCreateWithNoMaxParallelAnswerLeavesTheKeyNullOnDisk()
    {
        string cwd = Directory.CreateTempSubdirectory("claustrum-mcp-cast-none-").FullName;
        string previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = cwd;
        try
        {
            ClaustrumTools.CastCreate(new Dictionary<string, string> { ["builder"] = "claude:opus", [CastQuestionnaire.MaxParallelKey] = "not needed" });

            using JsonDocument onDisk = JsonDocument.Parse(File.ReadAllText(CastStore.PathFor(cwd, "default")));
            JsonElement builder = onDisk.RootElement.GetProperty("roles").GetProperty("builder");
            Assert.True(!builder.TryGetProperty("max_parallel", out JsonElement value) || value.ValueKind == JsonValueKind.Null);
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(cwd, recursive: true);
        }
    }

    // #63: `branch` on delegate and delegate_async reaches DelegateRequest.Branch through BuildRequest — a
    // branch that does not exist comes back as a `failed` RunResult naming it, not as an MCP error.
    [Fact]
    public async Task DelegateWithABranchThatDoesNotExistReturnsAFailedReceiptNamingItAsync()
    {
        string cwd = CreateGitRepo("claustrum-mcp-branch-");
        try
        {
            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", branch: "nosuch", cancellationToken: CancellationToken.None);

            using JsonDocument document = JsonDocument.Parse(json);
            Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
            Assert.Contains("--branch nosuch: no local branch of that name", document.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("worktree").ValueKind);
            Assert.False(Directory.Exists(Path.Combine(cwd, ".claustrum", "worktrees")));
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    [Fact]
    public async Task DelegateStartWithABranchThatDoesNotExistFailsTheJobsReceiptAsync()
    {
        string cwd = CreateGitRepo("claustrum-mcp-branch-async-");
        try
        {
            string startJson = ClaustrumTools.DelegateStart(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", branch: "nosuch");
            using JsonDocument started = JsonDocument.Parse(startJson);
            string jobId = started.RootElement.GetProperty("job_id").GetString() ?? "";

            // job_result answers only for a finished job, and the branch check runs git, so the job is polled first.
            Assert.Equal("done", (await PollUntilDoneAsync(jobId))?.State);
            using JsonDocument result = JsonDocument.Parse(await ClaustrumTools.JobResultAsync(jobId));

            Assert.Equal("failed", result.RootElement.GetProperty("status").GetString());
            Assert.Contains("--branch nosuch: no local branch of that name", result.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    // An empty branch is "not given": the run is the ordinary one and reaches the missing backend.
    [Fact]
    public async Task DelegateWithAnEmptyBranchIsNotAnIsolatedRunAsync()
    {
        string cwd = CreateGitRepo("claustrum-mcp-branch-empty-");
        try
        {
            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", branch: "", cancellationToken: CancellationToken.None);

            using JsonDocument document = JsonDocument.Parse(json);
            Assert.Equal("backend_missing", document.RootElement.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("worktree").ValueKind);
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    // A branch that does exist runs isolated on it: the receipt names the branch it was given, the worktree is
    // the new job's, and (the backend being missing) no commit.
    [Fact]
    public async Task DelegateWithAnExistingBranchRunsIsolatedOnItAsync()
    {
        string cwd = CreateGitRepo("claustrum-mcp-branch-ok-");
        try
        {
            RunGit(cwd, "branch", "feature/given");

            string json = await ClaustrumTools.DelegateAsync(role: "builder", brief: "hi", cwd: cwd, backend: "nonexistent", branch: "feature/given", cancellationToken: CancellationToken.None);

            using JsonDocument document = JsonDocument.Parse(json);
            string jobId = document.RootElement.GetProperty("job_id").GetString() ?? "";
            Assert.Equal("backend_missing", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("feature/given", document.RootElement.GetProperty("branch").GetString());
            Assert.Equal(Path.Combine(cwd, ".claustrum", "worktrees", jobId), document.RootElement.GetProperty("worktree").GetString());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("commit").ValueKind);
        }
        finally
        {
            TempTree.Delete(cwd);
        }
    }

    private static async Task<JobStatusInfo?> PollUntilDoneAsync(string jobId)
    {
        for (int attempt = 0; attempt < 300; attempt++)
        {
            JobStatusInfo? status = AppServices.JobManager.GetStatus(jobId);
            if (status is not { State: "running" })
                return status;

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        return null;
    }

    // Written directly, like DelegateEngineTests' own seed — the on-disk shape NOTES.md "Tree budget
    // accounting is a file ledger" documents, already spent down to its own cap.
    private void SeedExhaustedLedger(string treeId)
    {
        string directory = BudgetLedger.DirectoryFor(fixture.Platform, treeId);
        Directory.CreateDirectory(directory);
        BudgetLedgerEntry entry = new("seed", "builder", 5.00m, 5.00m, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(directory, "seed.json"), JsonSerializer.Serialize(entry, ClaustrumJsonContext.Default.BudgetLedgerEntry));
    }

    // Config.Load only reads claustrum.json from the git root (GitRootLocator walks up from cwd), so
    // the broken-config tests need a real repo, unlike every other cwd in this file — the same
    // CreateRepo/RunGit duplicated locally DelegateEngineTests already carries for the same reason.
    private static string CreateGitRepo(string prefix)
    {
        string dir = Directory.CreateTempSubdirectory(prefix).FullName;
        RunGit(dir, "init", "-q");
        RunGit(dir, "config", "user.email", "test@example.com");
        RunGit(dir, "config", "user.name", "claustrum-tests");
        File.WriteAllText(Path.Combine(dir, "seed.txt"), "seed\n");
        RunGit(dir, "add", "-A");
        RunGit(dir, "commit", "-q", "-m", "seed");
        return dir;
    }

    private static void RunGit(string cwd, params string[] args)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("git failed to start");
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr}");
    }
}
