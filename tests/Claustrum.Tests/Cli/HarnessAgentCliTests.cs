using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Claustrum.Cli;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Cli;

public sealed class HarnessAgentCliTests
{
    private const string Agent = "---\nname: builder\n---\nInstalled body.\n";

    [Fact]
    public async Task DoctorPrintsTheSourceValuesAndWinningLayersAsync()
    {
        using ClaustrumCli cli = ClaustrumCli.Initialized();
        cli.MarkAsGitRoot();
        Write(cli.Cwd, "claustrum.json", /*lang=json,strict*/ """{"role_source":"claustrum","roles":{"builder":{"source":"claustrum"}}}""");

        CliResult result = await cli.RunAsync(["backends", "doctor", "claude"], "", cli.Home,
            new Dictionary<string, string?> { ["CLAUSTRUM_ROLE_SOURCE"] = "harness" });

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        Assert.Contains("  role_source = harness  [Env]", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("  roles.builder.source = claustrum  [Repo]", result.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RolesShowFromANestedDirectoryStillShowsTheRoleWhenConfigIsMalformedAsync(bool malformed)
    {
        using ClaustrumCli cli = ClaustrumCli.Initialized();
        cli.MarkAsGitRoot();
        string cwd = Directory.CreateDirectory(Path.Combine(cli.Cwd, "nested", "leaf")).FullName;
        string path = Write(cli.Cwd, ".claude/agents/sub/team.md", Agent);
        Write(cli.Cwd, "claustrum.json", malformed ? "{ broken" : /*lang=json,strict*/ """{"role_source":"harness"}""");

        CliResult result = await cli.RunAsync(["roles", "show", "builder"], "", cli.Home, HarnessEnv(null), workingDirectory: cwd);

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        Assert.Contains("name:        builder", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("description:", result.Stdout, StringComparison.Ordinal);
        if (malformed)
        {
            Assert.Contains("cannot load configuration", result.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("harness:", result.Stdout, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"claude: harness:{path}", result.Stdout, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("opencode: falls back", result.Stdout, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsolationRelocatesTheAgentAtTheEquivalentCwdInsteadOfReusingCallersPathAsync(bool inWorktree)
    {
        FakeClaude.RequirePosixShell();
        using IsolatedRepo repo = new();
        repo.Script(new FakeClaudeScript { ArgvLog = repo.ArgvLog, Summary = "the isolated job ran" });
        Write(repo.Repo, "nested/keep.txt", "keep the subdirectory in both checkouts");
        repo.CommitAll("nested directory");
        if (!inWorktree)
            repo.Git("branch", "agent-checkout");
        string relative = Path.Combine("nested", ".claude", "agents", "team.md");
        string callerAgent = Write(repo.Repo, relative, Agent);
        repo.CommitAll("installed agent");
        if (inWorktree)
        {
            repo.Git("branch", "agent-checkout");
            File.Delete(callerAgent);
        }

        (CliResult process, JsonElement result) = await repo.RunBuilderWithEnvAsync(HarnessEnv("harness"), path: null,
            "--cwd", Path.Combine(repo.Repo, "nested"), "--branch", "agent-checkout", "--model", "claude:haiku", "--permission", "readonly", "--no-live");

        Assert.True(process.ExitCode == ExitCodes.Ok, process.Stderr);
        string id = StringProperty(result, "job_id");
        string worktree = StringProperty(result, "worktree");
        string expected = inWorktree ? $"harness:{Path.Combine(worktree, relative)}" : "library";
        Assert.Equal(expected, StringProperty(result, "role_source"));
        Assert.Equal(expected, StringProperty(repo.ReadResult(id), "role_source"));
        Assert.Equal("ok", StringProperty(result, "report_status"));

        string[] argv = File.ReadAllLines(repo.ArgvLog);
        string[] warnings = [.. result.GetProperty("warnings").EnumerateArray().Select(warning => warning.GetString() ?? "")];
        string system = File.ReadAllText(Path.Combine(repo.JobsRoot, id, "system.md"));
        if (inWorktree)
        {
            Assert.Equal("builder", argv[Array.IndexOf(argv, "--agent") + 1]);
            using JsonDocument request = JsonDocument.Parse(File.ReadAllText(Path.Combine(repo.JobsRoot, id, "request.json")));
            Assert.Equal(Path.Combine(worktree, "nested"), StringProperty(request.RootElement, "cwd"));
            Assert.DoesNotContain(warnings, IsSourceWarning);
            Assert.StartsWith("## Report format\n\nThe report format below replaces any other report format", system, StringComparison.Ordinal);
            Assert.DoesNotContain("Installed body", system, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("--agent", argv);
            Assert.Contains($"in worktree '{worktree}'", Assert.Single(warnings, IsSourceWarning), StringComparison.Ordinal);
            Assert.DoesNotContain("replaces any other report format", system, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ALocalRoleIsReportedOnStdoutAndInThePersistedReceiptAsync()
    {
        using IsolatedRepo repo = new();
        Write(repo.Repo, ".claustrum/roles/builder/role.json", /*lang=json,strict*/ """{"description":"Project builder"}""");

        (CliResult process, JsonElement result) = await repo.RunBuilderWithEnvAsync(HarnessEnv(null));

        Assert.True(process.ExitCode == ExitCodes.Ok, process.Stderr);
        string id = StringProperty(result, "job_id");
        Assert.Equal("local", StringProperty(result, "role_source"));
        Assert.Equal("local", StringProperty(repo.ReadResult(id), "role_source"));
    }

    // Measured 2026-12-28 with `claustrum run` in a repository with no installed agents (same role, tier, no local override), when the
    // builder's report text on questions changed; re-measure that way when the role library changes, never copy this test's own output.
    // Normalize checkout line endings only.
    [Theory]
    [InlineData("claude", "0C4DB3CD30E1E62FBD604426AA1FFCFEFB2FE5AD3DB1A0C17D30DDA410D352ED")]
    [InlineData("opencode", "87E20E23CBB2D7B0D4803448DD7CE5E4956C6C6C3356A714531F952AD2A0EF59")]
    public async Task DefaultSystemMdIsUnchangedEvenWithTeamAgentsPresentAsync(string backend, string hash)
    {
        using IsolatedRepo repo = new();
        Write(repo.Repo, ".claude/agents/team.md", Agent);
        Write(repo.Repo, ".opencode/agents/builder.md", Agent);
        // Use the fake Claude binary directly: only the system.md written before launch matters for opencode.
        JsonEncodedText path = JsonEncodedText.Encode(repo.ScriptPath);
        string config = $$$$"""{"backends":{"claude":{"path":"{{{{path}}}}"},"opencode":{"path":"{{{{path}}}}"}}}""";
        Write(repo.Repo, "claustrum.json", config);

        (_, JsonElement result) = await repo.RunBuilderWithEnvAsync(HarnessEnv(null), path: null,
            "--tier", "high", "--model", $"{backend}:fake", "--permission", "readonly");

        string system = File.ReadAllText(Path.Combine(repo.JobsRoot, StringProperty(result, "job_id"), "system.md"));
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(system.Replace("\r\n", "\n", StringComparison.Ordinal)))));
        Assert.Equal("library", StringProperty(result, "role_source"));
        Assert.DoesNotContain(result.GetProperty("warnings").EnumerateArray(), warning => IsSourceWarning(warning.GetString() ?? ""));
    }

    private static Dictionary<string, string?> HarnessEnv(string? source) => new()
    {
        ["CLAUSTRUM_ROLE_SOURCE"] = source,
        ["CLAUDE_CONFIG_DIR"] = ".unused-claude-config",
        ["OPENCODE_CONFIG_DIR"] = ".unused-opencode-config",
    };

    private static bool IsSourceWarning(string warning) => warning.Contains("falling back to the Claustrum render", StringComparison.Ordinal);

    private static string StringProperty(JsonElement result, string name) => Assert.IsType<string>(result.GetProperty(name).GetString());

    private static string Write(string root, string relative, string body)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? root);
        File.WriteAllText(path, body);
        return path;
    }
}
