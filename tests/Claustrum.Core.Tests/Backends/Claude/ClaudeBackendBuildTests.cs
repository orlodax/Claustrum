using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Jobs;
using Claustrum.Core.Model;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests.Backends.Claude;

// Golden argv per docs/PLAN.md §A3's permission table. Every case is asserted as the *exact*
// ordered argument list ClaudeBackend.Build produces, not a subset match, so an accidental reorder
// or a dropped flag fails loudly.
public sealed class ClaudeBackendBuildTests
{
    private readonly ClaudeBackend backend = new(new FakePlatform());

    // #143: a readonly role runs the read verbs of git and gh as words (`git diff`, then `git diff *`), never the prefix `git diff*` that
    // also let `git difftool -x <cmd>` through, and never `gh pr *`, which merged and closed. Spelled out here, not read from the code.
    private const string ReadOnlyAllowed =
        "Read,Glob,Grep,Bash(git diff),Bash(git diff *),Bash(git log),Bash(git log *),Bash(git show),Bash(git show *),Bash(git status),Bash(git status *),Bash(git rev-parse *),"
        + "Bash(gh pr view *),Bash(gh pr diff *),Bash(gh pr list),Bash(gh pr list *),Bash(gh pr checks *),Bash(gh issue view *),Bash(gh issue list),Bash(gh issue list *)";

    private static ClaudeBackend BackendFor(bool console)
    {
        FakePlatform platform = new();
        if (console)
            platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = "sk-ant-api03-bogus-console";
        return new ClaudeBackend(platform, console);
    }

    private static ResolvedRun MakeRun(
        PermissionPolicy permission,
        decimal? budget = null,
        string effort = "high",
        string? resume = null,
        bool stream = false,
        Dictionary<string, string>? env = null,
        string brief = "do the thing",
        bool blind = false,
        bool hasReport = true,
        bool live = false) => new(
            Role: new ResolvedRole("builder", "system body", "claude", "sonnet", effort, permission, Blind: blind, HasReport: hasReport),
            Brief: brief,
            Cwd: "/repo",
            BudgetUsd: budget,
            ResumeSession: resume,
            AttachFiles: [],
            Stream: stream,
            SystemPromptFilePath: "/job/system.md",
            JobDirectory: "/job",
            Env: env ?? [],
            Live: live);

    [Fact]
    public void ReadOnlySetsPlanModeAndAllowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.ReadOnly, [])));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "plan", "--permission-prompts", "none",
            "--allowedTools", ReadOnlyAllowed,
            "--effort", "high",
        ], spec.Args);
    }

    // #54: ReadOnly used to drop its deny list, though `Bash(gh pr *)` also allows `gh pr merge`.
    [Fact]
    public void ReadOnlyAppliesDenyPatternsRightAfterItsAllowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.ReadOnly, ["gh pr merge"])));

        int allowed = Array.IndexOf(spec.Args, "--allowedTools");
        Assert.Equal(["--disallowedTools", "Bash(gh pr merge),Bash(gh pr merge *)"], spec.Args[(allowed + 2)..(allowed + 4)]);
    }

    [Theory]
    [InlineData(false, "xhigh")]
    [InlineData(true, "max")]
    public void InstalledReadonlyAgentUsesTheBaseNameAndDontAsk(bool console, string effort)
    {
        ClaudeBackend target = BackendFor(console);
        ResolvedRun run = MakeRun(new PermissionPolicy(PermissionLevel.ReadOnly, ["git push"]), budget: 2m, effort: effort);
        ProcessSpec spec = target.Build(run with { Role = run.Role with { AgentName = "builder" } });

        int model = Array.IndexOf(spec.Args, "--model");
        Assert.Equal(["--model", "sonnet", "--agent", "builder"], spec.Args[model..(model + 4)]);
        int mode = Array.IndexOf(spec.Args, "--permission-mode");
        Assert.Equal(["--permission-mode", "dontAsk", "--permission-prompts", "none", "--allowedTools", ReadOnlyAllowed,
            "--disallowedTools", "Edit,Write,NotebookEdit", "--disallowedTools", "Bash(git push),Bash(git push *)"], spec.Args[mode..(mode + 10)]);
        Assert.Equal(effort, spec.Args[Array.IndexOf(spec.Args, "--effort") + 1]);
        Assert.Equal("/job/system.md", spec.Args[Array.IndexOf(spec.Args, "--append-system-prompt-file") + 1]);
    }

    [Theory]
    [InlineData(PermissionLevel.Edit)]
    [InlineData(PermissionLevel.Shell)]
    [InlineData(PermissionLevel.EditShell)]
    [InlineData(PermissionLevel.Full)]
    public void InstallingAnAgentChangesOnlyTheAgentFlagAtOtherPermissionLevels(PermissionLevel level)
    {
        ResolvedRun run = MakeRun(new PermissionPolicy(level, ["git push"]), budget: 2m);
        foreach (bool console in new[] { false, true })
        {
            ClaudeBackend target = BackendFor(console);
            string[] installed = target.Build(run with { Role = run.Role with { AgentName = "builder" } }).Args;
            int agent = Array.IndexOf(installed, "--agent");
            Assert.Equal("builder", installed[agent + 1]);
            string[] withoutAgent = [.. installed[..agent], .. installed[(agent + 2)..]];
            Assert.Equal(target.Build(run).Args, withoutAgent);
        }
    }

    [Fact]
    public void EditDisallowsBash()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Edit, [])));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "acceptEdits", "--permission-prompts", "none",
            "--disallowedTools", "Bash",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void EditShellWithDenyAppendsDisallowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.EditShell, ["git push"])));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "acceptEdits", "--permission-prompts", "none",
            "--allowedTools", "Edit,Write,Read,Glob,Grep,Bash(*)",
            "--disallowedTools", "Bash(git push),Bash(git push *)",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void EditShellWithMultipleDenyJoinsThem()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.EditShell, ["git push", "rm -rf"])));

        Assert.Contains("--disallowedTools", spec.Args);
        Assert.Contains("Bash(git push),Bash(git push *),Bash(rm -rf),Bash(rm -rf *)", spec.Args);
    }

    // The word form (`git push *`) is what keeps `git push-all`-style siblings of a denied verb open, and
    // the exact form beside it keeps the bare verb denied (ClaudeBackend.BashDenyRules): both per entry,
    // in entry order, in the one --disallowedTools value (EditShell) or beside the built-in write-tool
    // block (Shell), and never the old `Bash(git push*)` prefix.
    [Fact]
    public void EveryDenyEntryBecomesItsExactAndItsWordFormInOrder()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.EditShell, ["git push", "git commit", "rm -rf"])));

        int flag = Array.IndexOf(spec.Args, "--disallowedTools");
        Assert.Equal(
            "Bash(git push),Bash(git push *),Bash(git commit),Bash(git commit *),Bash(rm -rf),Bash(rm -rf *)",
            spec.Args[flag + 1]);
        Assert.Single(spec.Args, arg => arg == "--disallowedTools");
        Assert.DoesNotContain(spec.Args, arg => arg.Contains("push*", StringComparison.Ordinal));
    }

    [Fact]
    public void ShellKeepsTheWriteToolBlockAndAddsTheDenyRulesAsASecondDisallowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Shell, ["git push", "rm -rf"])));

        int start = Array.IndexOf(spec.Args, "--permission-mode");
        Assert.Equal(
        [
            "--permission-mode", "dontAsk", "--permission-prompts", "none",
            "--allowedTools", "Read,Glob,Grep,Bash(*)",
            "--disallowedTools", "Edit,Write,NotebookEdit",
            "--disallowedTools", "Bash(git push),Bash(git push *),Bash(rm -rf),Bash(rm -rf *)",
        ], spec.Args[start..(start + 10)]);
    }

    // An entry that carries its own `*` ("git push*", the old prefix style a user's claustrum.json may
    // still hold) is not rewritten: the exact rule and the word-form rule are both built from it as
    // typed, which is why the bare `Bash(git push*)` survives as the exact one.
    [Theory]
    [InlineData(PermissionLevel.Shell)]
    [InlineData(PermissionLevel.EditShell)]
    public void ADenyEntryThatEndsInAStarYieldsBothItsExactAndItsWordForm(PermissionLevel level)
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(level, ["git push*"])));

        Assert.Contains("Bash(git push*),Bash(git push* *)", spec.Args);
    }

    [Fact]
    public void EditShellWithoutDenyOmitsDisallowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.EditShell, [])));

        Assert.DoesNotContain("--disallowedTools", spec.Args);
    }

    [Fact]
    public void FullSkipsPermissionsButStillSuppressesPrompts()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, [])));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--dangerously-skip-permissions", "--permission-prompts", "none",
            "--effort", "high",
        ], spec.Args);
    }

    [Theory]
    [InlineData(PermissionLevel.ReadOnly)]
    [InlineData(PermissionLevel.Shell)]
    [InlineData(PermissionLevel.Edit)]
    [InlineData(PermissionLevel.EditShell)]
    [InlineData(PermissionLevel.Full)]
    public void EveryPermissionLevelPassesPermissionPromptsNone(PermissionLevel level)
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(level, [])));

        int index = Array.IndexOf(spec.Args, "--permission-prompts");
        Assert.True(index >= 0 && index + 1 < spec.Args.Length);
        Assert.Equal("none", spec.Args[index + 1]);
    }

    [Fact]
    public void BudgetIsPassedWithInvariantFormatting()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), budget: 1.5m));

        int index = Array.IndexOf(spec.Args, "--max-budget-usd");
        Assert.True(index >= 0);
        Assert.Equal("1.5", spec.Args[index + 1]);
    }

    [Fact]
    public void MissingBudgetOmitsFlag()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), budget: null));

        Assert.DoesNotContain("--max-budget-usd", spec.Args);
    }

    [Fact]
    public void EmptyEffortOmitsFlag()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), effort: ""));

        Assert.DoesNotContain("--effort", spec.Args);
    }

    [Fact]
    public void ResumeIsAppendedAndNoSessionPersistenceIsOmitted()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), resume: "sess-123"));

        Assert.DoesNotContain("--no-session-persistence", spec.Args);
        int index = Array.IndexOf(spec.Args, "--resume");
        Assert.True(index >= 0);
        Assert.Equal("sess-123", spec.Args[index + 1]);
    }

    // #127: a non-blind role with a report can end needs_input, which `jobs answer` continues with --resume: its session must be saved.
    [Fact]
    public void ANonBlindRoleWithAReportSavesItsSession()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), resume: null));

        Assert.DoesNotContain("--no-session-persistence", spec.Args);
        Assert.DoesNotContain("--resume", spec.Args);
    }

    // A blind role's report status is ignored (it cannot ask), and a role with no report has nothing to resume for.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ARoleThatCannotEndNeedsInputKeepsNoSessionPersistence(bool blind, bool hasReport)
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), blind: blind, hasReport: hasReport));

        Assert.Contains("--no-session-persistence", spec.Args);
    }

    [Fact]
    public void AResumeNeverCarriesNoSessionPersistenceWhateverTheRole()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), resume: "sess-1", blind: true, hasReport: false));

        Assert.DoesNotContain("--no-session-persistence", spec.Args);
    }

    // #127 finding 4: --replay-user-messages is what lets Claustrum see a human message claude has taken; the brief's stdin line carries a uuid
    // that the echo names.
    [Fact]
    public void ALiveRunReplaysUserMessagesAndPutsAUuidOnTheBriefLine()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), live: true));

        int input = Array.IndexOf(spec.Args, "--input-format");
        Assert.Equal(["--input-format", "stream-json", "--replay-user-messages"], spec.Args[input..(input + 3)]);
        string line = Assert.Single(spec.StdinText!.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(line);
        Assert.True(Guid.TryParse(document.RootElement.GetProperty("uuid").GetString(), out _));
    }

    [Fact]
    public void AOneShotRunHasNeitherTheReplayFlagNorAUuid()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, [])));

        Assert.DoesNotContain("--replay-user-messages", spec.Args);
        Assert.Equal("do the thing", spec.StdinText);
    }

    [Fact]
    public void StreamingUsesStreamJsonAndVerbose()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), stream: true));

        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose"], spec.Args[..4]);
    }

    [Fact]
    public void NonStreamingStillUsesStreamJsonSoJobsFollowHasEventsToRead()
    {
        // 2026-10-15 (#123): --stream only gates the stderr echo; the argv is stream-json either way.
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), stream: false));

        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose"], spec.Args[..4]);
    }

    // #68: the brief rides on stdin, so it shows in no process listing (a tester's `pgrep -f` pattern
    // quoted in a brief matched the job running it) and no longer counts against the argv length cap.
    [Fact]
    public void BriefGoesOnStdinAndNowhereOnArgv()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, [])));

        Assert.Equal("do the thing", spec.StdinText);
        Assert.DoesNotContain(spec.Args, arg => arg.Contains("do the thing", StringComparison.Ordinal));
    }

    [Fact]
    public void AResumedRunStillTakesItsBriefOnStdin()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), resume: "sess-123"));

        Assert.Equal("do the thing", spec.StdinText);
        Assert.Equal(["--resume", "sess-123"], spec.Args[^2..]);
        Assert.DoesNotContain(spec.Args, arg => arg.Contains("do the thing", StringComparison.Ordinal));
    }

    // A brief long enough to break a command line (Windows caps it at 32,767 characters) or to carry
    // every shell metacharacter reaches the child byte for byte, because nothing parses stdin.
    [Fact]
    public void ALongAwkwardBriefIsPassedVerbatimOnStdin()
    {
        string brief = string.Concat(Enumerable.Repeat("quote \" backtick ` dollar $HOME newline\n \u20AC ", 2000));

        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), brief: brief));

        Assert.Equal(brief, spec.StdinText);
        Assert.True(spec.Args.Sum(arg => arg.Length) < 1000, "argv must not grow with the brief");
    }

    // The rung ui-reviewer needs: run the app, never edit it. ReadOnly withholds the shell it uses to start a dev server; EditShell hands
    // it write access its own role rules forbid. #140: not plan mode, which refused every walk that wrote app data; dontAsk runs what
    // the allow-list names (Bash and the read tools, plus the role's MCP servers) and denies the rest without a prompt, and the edit
    // built-ins are disallowed. With no MCP server named, `--allowedTools` holds the built-ins alone.
    [Fact]
    public void ShellRunsInDontAskModeAllowsTheShellAndDisallowsTheEditTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Shell, [])));

        Assert.Equal("dontAsk", spec.Args[Array.IndexOf(spec.Args, "--permission-mode") + 1]);
        Assert.DoesNotContain("plan", spec.Args);
        Assert.Equal("Read,Glob,Grep,Bash(*)", spec.Args[Array.IndexOf(spec.Args, "--allowedTools") + 1]);
        Assert.Equal("Edit,Write,NotebookEdit", spec.Args[Array.IndexOf(spec.Args, "--disallowedTools") + 1]);
    }

    [Fact]
    public void ShellStillAppliesTheRolesDenyPatternsToBash()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Shell, ["git push"])));

        Assert.Contains("Bash(git push),Bash(git push *)", spec.Args);
    }

    // issue #19: a spawned architect (request env carries BudgetLedger.TreeVariable) must not keep
    // Claude Code's native subagent tool — a native subagent would run outside the cast and outside
    // the tree budget ledger. Every permission level's own exact argv, with the tree block landing
    // immediately after the level's own flags and before session/budget/effort — golden-exact, the
    // same style as the plain per-level tests above, so a reorder or a dropped flag fails loudly.
    private static Dictionary<string, string> TreeEnv() => new() { [BudgetLedger.TreeVariable] = "job-x" };

    [Fact]
    public void ReadOnlyUnderATreeAddsDisallowedToolsRightAfterItsOwnAllowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.ReadOnly, []), env: TreeEnv()));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "plan", "--permission-prompts", "none",
            "--allowedTools", ReadOnlyAllowed,
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void ShellUnderATreeAddsDisallowedToolsAsASecondOccurrence()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Shell, []), env: TreeEnv()));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "dontAsk", "--permission-prompts", "none",
            "--allowedTools", "Read,Glob,Grep,Bash(*)",
            "--disallowedTools", "Edit,Write,NotebookEdit",
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void EditUnderATreeAddsDisallowedToolsAsASecondOccurrence()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Edit, []), env: TreeEnv()));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "acceptEdits", "--permission-prompts", "none",
            "--disallowedTools", "Bash",
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void EditShellUnderATreeAddsDisallowedToolsRightAfterItsOwnAllowedTools()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.EditShell, []), env: TreeEnv()));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--permission-mode", "acceptEdits", "--permission-prompts", "none",
            "--allowedTools", "Edit,Write,Read,Glob,Grep,Bash(*)",
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
        ], spec.Args);
    }

    [Fact]
    public void FullUnderATreeStillAddsDisallowedToolsDespiteSkippingPermissions()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), env: TreeEnv()));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--dangerously-skip-permissions", "--permission-prompts", "none",
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
        ], spec.Args);
    }

    // A resume never carries --no-session-persistence, and --effort still follows the tree block before
    // --resume. Since #68 no positional follows the argv at all (the brief is on stdin), so the
    // variadic --disallowedTools has nothing to swallow whatever comes last.
    [Fact]
    public void ResumingUnderATreeStillAddsDisallowedToolsRightAfterThePermissionBlock()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), env: TreeEnv(), resume: "sess-123"));

        Assert.Equal(
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", "sonnet",
            "--append-system-prompt-file", "/job/system.md",
            "--strict-mcp-config",
            "--dangerously-skip-permissions", "--permission-prompts", "none",
            "--disallowedTools", "Agent,Task",
            "--effort", "high",
            "--resume", "sess-123",
        ], spec.Args);
    }

    [Theory]
    [InlineData(PermissionLevel.ReadOnly)]
    [InlineData(PermissionLevel.Shell)]
    [InlineData(PermissionLevel.Edit)]
    [InlineData(PermissionLevel.EditShell)]
    [InlineData(PermissionLevel.Full)]
    public void EveryLevelAddsDisallowedToolsExactlyOnceUnderATree(PermissionLevel level)
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(level, []), env: TreeEnv()));

        int occurrences = 0;
        for (int i = 0; i < spec.Args.Length - 1; i++)
        {
            if (spec.Args[i] == "--disallowedTools" && spec.Args[i + 1] == "Agent,Task")
                occurrences++;
        }

        Assert.Equal(1, occurrences);
    }

    [Theory]
    [InlineData(PermissionLevel.ReadOnly)]
    [InlineData(PermissionLevel.Shell)]
    [InlineData(PermissionLevel.Edit)]
    [InlineData(PermissionLevel.EditShell)]
    [InlineData(PermissionLevel.Full)]
    public void NoTreeVariableOmitsDisallowedToolsForTheSubagent(PermissionLevel level)
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(level, [])));

        Assert.DoesNotContain("Agent,Task", spec.Args);
    }

    // An env key that is not BudgetLedger.TreeVariable must change nothing — the block is keyed on
    // that one name, not on "any env was passed".
    [Fact]
    public void AnUnrelatedEnvKeyAddsNothing()
    {
        ProcessSpec spec = backend.Build(MakeRun(new PermissionPolicy(PermissionLevel.Full, []), env: new Dictionary<string, string> { ["FOO"] = "bar" }));

        Assert.DoesNotContain("Agent,Task", spec.Args);
    }
}
