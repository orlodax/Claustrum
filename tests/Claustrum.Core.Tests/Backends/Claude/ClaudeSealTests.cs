using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Model;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests.Backends.Claude;

public sealed class ClaudeSealTests
{
    // The `init` lines of Claude Code 2.1.358 (recorded 2026-12-26), cut to the fields the check reads; names of the machine's own plugins replaced.
    private const string SealedInit = /*lang=json,strict*/
        """{"type":"system","subtype":"init","claude_code_version":"2.1.358","tools":["Glob","Read"],"mcp_servers":[],"permissionMode":"dontAsk","plugins":[{"name":"cc-plugin-privacy","path":"builtin","source":"cc-plugin-privacy@builtin"}],"additional_directories":[]}""";

    private const string OpenInit = /*lang=json,strict*/
        """{"type":"system","subtype":"init","tools":["Task","Bash","Read"],"mcp_servers":[{"name":"mail","status":"connected"}],"permissionMode":"plan","plugins":[{"name":"cc-plugin-privacy","source":"cc-plugin-privacy@builtin"},{"name":"notes","source":"notes@synced"}],"memory_paths":{"auto":"/home/u/memory/"}}""";

    private const string Result = /*lang=json,strict*/ """{"type":"result","subtype":"success","result":"done"}""";

    private readonly ClaudeBackend backend = new(new FakePlatform());

    private static ResolvedRun MakeRun(string[] tools, string[]? deny = null, decimal? budget = null, string effort = "") => new(
        Role: new ResolvedRole("mc-x", "system body", "claude", "opus", effort, new PermissionPolicy(PermissionLevel.ReadOnly, deny ?? []), Blind: false, HasReport: false, Sealed: new SealedStart(tools)),
        Brief: "<problem>\nwords\n</problem>", Cwd: "/room", BudgetUsd: budget, ResumeSession: null, AttachFiles: [], Stream: false,
        SystemPromptFilePath: "/job/system.md", JobDirectory: "/job", Env: []);

    [Fact]
    public void ASealedRunReplacesTheSystemPromptAndNamesItsToolsExactly()
    {
        ProcessSpec spec = backend.Build(MakeRun(["WebSearch", "WebFetch"], budget: 1.5m, effort: "high"));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "opus",
            "--system-prompt-file", "/job/system.md",
            "--safe-mode", "--restricted", "--strict-mcp-config", "--tools", "WebSearch,WebFetch",
            "--permission-mode", "dontAsk", "--permission-prompts", "none",
            "--allowedTools", "WebSearch,WebFetch",
            "--no-session-persistence",
            "--max-budget-usd", "1.5", "--effort", "high",
        ], spec.Args);
        Assert.Equal("<problem>\nwords\n</problem>", spec.StdinText);
        Assert.Empty(spec.McpServers ?? ["not decided"]);
    }

    // The rule ends at the first bracket and is split at a comma, so those become a pattern for any one character.
    [Fact]
    public void AClosedFileIsNamedInARuleThatItsOwnPathCannotEnd()
    {
        ResolvedRun run = MakeRun(["Read"]);
        run = run with { Role = run.Role with { Sealed = new SealedStart(["Read"]) { ClosedFiles = ["/home/u/plan.md", "/x/Odoo (copy), 2/a[1].md"] } } };

        string[] args = backend.Build(run).Args;

        string[] rules = [.. args.Index().Where(arg => arg.Index > 0 && args[arg.Index - 1] == "--disallowedTools").Select(arg => arg.Item)];
        Assert.Equal(["Read(//home/u/plan.md)", @"Read(//x/Odoo ?copy?? 2/a\[1\].md)"], rules);
    }

    [Fact]
    public void ARoleWithNoToolsIsOfferedNoneInsteadOfTheDefaultSet()
    {
        string[] args = backend.Build(MakeRun([])).Args;

        Assert.Equal("", args[Array.IndexOf(args, "--tools") + 1]);
        Assert.DoesNotContain("--allowedTools", args);
    }

    [Fact]
    public void TheDenyListHoldsForASealedRunWithBash()
    {
        string[] args = backend.Build(MakeRun(["Read", "Bash"], deny: ["git push"])).Args;

        Assert.Equal("Bash(git push),Bash(git push *)", args[Array.IndexOf(args, "--disallowedTools") + 1]);
        Assert.DoesNotContain("--disallowedTools", backend.Build(MakeRun(["Read"], deny: ["git push"])).Args);
    }

    [Fact]
    public void OnlyTheSubscriptionSpellingSeals()
    {
        Assert.True(backend.CanSeal);
        Assert.False(new ClaudeBackend(new FakePlatform(), console: true).CanSeal);
    }

    [Fact]
    public void ARunThatLoadedOnlyItsToolsHasNoBreach() =>
        Assert.Null(backend.SealBreach($"{SealedInit}\n{Result}", new SealedStart(["Read", "Glob", "Grep"])));

    [Fact]
    public void EverythingLoadedBeyondTheSealIsNamed() =>
        Assert.Equal(
            "the seal did not hold: claude also loaded tools Task, Bash; MCP servers mail; plugins notes; the user's memory",
            backend.SealBreach($"{OpenInit}\n{Result}", new SealedStart(["Read"])));

    // An answer that quotes an init line is not one, and a line cut short proves nothing.
    [Fact]
    public void ARunThatDoesNotSayWhatItLoadedIsNotProvenSealed()
    {
        const string Quoted = /*lang=json,strict*/ """{"type":"assistant","message":"{\"type\":\"system\",\"subtype\":\"init\"}"}""";

        foreach (string stdout in new[] { "", Result, SealedInit[..60], Quoted })
            Assert.Equal("the seal is not proven: claude did not say what it loaded", backend.SealBreach(stdout, new SealedStart([])));
    }

    [Theory]
    [InlineData("\"claude_code_version\":\"2.1.358\"", "\"claude_code_version\":\"2.1.269\"", "claude 2.1.269 is not known to seal, 2.1.358 is")]
    [InlineData("\"claude_code_version\":\"2.1.358\",", "", "claude of an unknown version is not known to seal, 2.1.358 is")]
    [InlineData("\"mcp_servers\":[],", "", "claude did not list its mcp_servers")]
    [InlineData("\"tools\":[\"Glob\",\"Read\"],", "", "claude did not list its tools")]
    public void AnInitLineThatLeavesSomethingOutProvesNothing(string stated, string instead, string reason) =>
        Assert.Equal($"the seal is not proven: {reason}", backend.SealBreach(SealedInit.Replace(stated, instead, StringComparison.Ordinal), new SealedStart(["Read", "Glob"])));

    [Theory]
    [InlineData("2.1.400")]
    [InlineData("3.0.0-beta.1")]
    public void ALaterClaudeIsTakenAtItsWord(string version) =>
        Assert.Null(backend.SealBreach(SealedInit.Replace("2.1.358", version, StringComparison.Ordinal), new SealedStart(["Read", "Glob"])));

    [Fact]
    public void ADirectoryBesideItsOwnIsABreach() =>
        Assert.Equal(
            "the seal did not hold: claude also loaded directories beside its own",
            backend.SealBreach(SealedInit.Replace("\"additional_directories\":[]", "\"additional_directories\":[\"/home/u\"]", StringComparison.Ordinal), new SealedStart(["Read", "Glob"])));
}
