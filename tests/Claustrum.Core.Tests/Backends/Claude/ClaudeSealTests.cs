using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Model;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests.Backends.Claude;

public sealed class ClaudeSealTests
{
    // The `init` lines of Claude Code 2.1.358 (recorded 2026-12-26), cut to the fields the check reads; names of the machine's own plugins replaced.
    private const string SealedInit = /*lang=json,strict*/
        """{"type":"system","subtype":"init","tools":["Glob","Read"],"mcp_servers":[],"permissionMode":"dontAsk","plugins":[{"name":"cc-plugin-privacy","path":"builtin","source":"cc-plugin-privacy@builtin"}]}""";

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
}
