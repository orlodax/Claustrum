using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Config;
using Claustrum.Core.Model;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests.Backends.Claude;

// #159: `claude-console` is the claude binary paid by a Console API key (CLAUSTRUM_ANTHROPIC_API_KEY, handed to the child as ANTHROPIC_API_KEY),
// `claude` is the subscription and drops that same key when a nested run inherits it. Keys here are bogus strings: nothing is ever sent anywhere.
public sealed class ClaudeBackendConsoleBuildTests
{
    private const string Key = "sk-ant-api03-bogus-console";
    private const string OtherKey = "sk-ant-api03-bogus-other";
    private const string Settings = /*lang=json,strict*/ """{"env":{"ANTHROPIC_BASE_URL":"https://api.anthropic.com"}}""";

    private static readonly string[] consoleRemoved =
        ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY"];

    private static ClaudeBackend Console(FakePlatform platform) => new(platform, console: true);

    private static ClaudeBackend Subscription(FakePlatform platform) => new(platform);

    private static FakePlatform Unix(string? consoleKey = null) => WithKey(new FakePlatform { Os = ClaustrumOs.Linux }, consoleKey);

    private static FakePlatform Windows(string? consoleKey = null) => WithKey(new FakePlatform { Os = ClaustrumOs.Windows }, consoleKey);

    private static FakePlatform WithKey(FakePlatform platform, string? consoleKey)
    {
        if (consoleKey is not null)
            platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = consoleKey;
        return platform;
    }

    private static ResolvedRun MakeRun(Dictionary<string, string>? env = null, string? resume = null, bool live = false) => new(
        Role: new ResolvedRole("builder", "system body", "claude", "sonnet", "high", new PermissionPolicy(PermissionLevel.Edit, []), Blind: false, HasReport: true),
        Brief: "do the thing",
        Cwd: "/repo",
        BudgetUsd: null,
        ResumeSession: resume,
        AttachFiles: [],
        Stream: false,
        SystemPromptFilePath: "/job/system.md",
        JobDirectory: "/job",
        Env: env ?? [],
        Live: live);

    // ---- claude-console ----------------------------------------------------------------------------------------

    [Fact]
    public void TheConsoleBackendIsClaudesBinaryUnderItsOwnNameAndClaudesHarness()
    {
        ClaudeBackend backend = Console(Unix(Key));
        ProcessSpec spec = backend.Build(MakeRun());

        Assert.Equal("claude-console", backend.Name);
        Assert.Equal("claude", backend.Harness);
        Assert.Equal("claude", spec.Exe);
        Assert.Equal("claude", Subscription(Unix()).Name);
        Assert.Equal("claude", Subscription(Unix()).Harness);
    }

    [Fact]
    public void TheKeyFromThePlatformReachesTheChildAsAnthropicApiKey()
    {
        ProcessSpec spec = Console(Unix(Key)).Build(MakeRun());

        Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
    }

    [Fact]
    public void TheCallersEnvBeatsThePlatformForTheKey()
    {
        ProcessSpec spec = Console(Unix(OtherKey)).Build(MakeRun(new() { [ClaudeBackend.ConsoleKeyVariable] = Key }));

        Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
        Assert.Equal(Key, spec.Env[ClaudeBackend.ConsoleKeyVariable]);
    }

    [Fact]
    public void ACallersOwnAnthropicApiKeyIsOverriddenAndTheCallersDictionaryIsNotMutated()
    {
        Dictionary<string, string> callerEnv = new() { ["ANTHROPIC_API_KEY"] = OtherKey, ["KEEP"] = "1" };

        ProcessSpec spec = Console(Unix(Key)).Build(MakeRun(callerEnv));

        Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
        Assert.Equal("1", spec.Env["KEEP"]);
        Assert.Equal(new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = OtherKey, ["KEEP"] = "1" }, callerEnv);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ANoKeyOrAnEmptyOneRefusesTheRunNamingTheVariableAndNeverAKeyValue(string? configured)
    {
        // A caller's own ANTHROPIC_API_KEY is not the Console key and must not rescue the run (or be echoed).
        FakePlatform platform = Unix();
        if (configured is not null)
            platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = configured;

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            Console(platform).Build(MakeRun(new() { ["ANTHROPIC_API_KEY"] = OtherKey })));

        Assert.Contains("CLAUSTRUM_ANTHROPIC_API_KEY", error.Message, StringComparison.Ordinal);
        Assert.Contains("was not started", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyKeyInTheCallersEnvRefusesTheRunEvenWhenThePlatformHasOne()
    {
        // The caller's `--env` is first: an explicit empty value is the choice, not a gap to fill from the parent.
        Assert.Throws<InvalidOperationException>(() => Console(Unix(Key)).Build(MakeRun(new() { [ClaudeBackend.ConsoleKeyVariable] = "" })));
    }

    [Fact]
    public void TheChildNeverGetsWhatOutranksTheKeyOrSendsItElsewhere()
    {
        ProcessSpec spec = Console(Unix(Key)).Build(MakeRun());

        Assert.Equal(consoleRemoved, spec.RemoveEnv ?? []);
    }

    [Fact]
    public void TheSettingsFlagPinsTheBaseUrlToAnthropicsOwnEndpointInTheOneJsonItIsGiven()
    {
        ProcessSpec spec = Console(Unix(Key)).Build(MakeRun());

        int flag = Array.IndexOf(spec.Args, "--settings");
        Assert.True(flag >= 0);
        Assert.Equal(Settings, spec.Args[flag + 1]);
        Assert.Single(spec.Args, "--settings");
    }

    [Fact]
    public void TheSettingsFlagAlsoRidesAResumeBuildAndALiveBuild()
    {
        ProcessSpec resumed = Console(Unix(Key)).Build(MakeRun(resume: "sess-1"));
        ProcessSpec live = Console(Unix(Key)).Build(MakeRun(live: true));

        foreach (ProcessSpec spec in new[] { resumed, live })
        {
            int flag = Array.IndexOf(spec.Args, "--settings");
            Assert.True(flag >= 0);
            Assert.Equal(Settings, spec.Args[flag + 1]);
            Assert.Equal(consoleRemoved, spec.RemoveEnv ?? []);
            Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
        }

        Assert.Contains("--resume", resumed.Args);
        Assert.Contains("--input-format", live.Args);
    }

    // ---- claude (subscription) ---------------------------------------------------------------------------------

    [Fact]
    public void TheSubscriptionSpellingNeverPassesSettings()
    {
        ProcessSpec spec = Subscription(Unix(Key)).Build(MakeRun());

        Assert.DoesNotContain("--settings", spec.Args);
    }

    [Fact]
    public void AnAnthropicApiKeyEqualToTheConsoleKeyFromThePlatformIsDroppedFromTheSubscriptionChild()
    {
        Dictionary<string, string> callerEnv = new() { ["ANTHROPIC_API_KEY"] = Key, ["KEEP"] = "1" };

        ProcessSpec spec = Subscription(Unix(Key)).Build(MakeRun(callerEnv));

        Assert.Equal(["ANTHROPIC_API_KEY"], spec.RemoveEnv ?? []);
        Assert.False(spec.Env.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.Equal("1", spec.Env["KEEP"]);
        Assert.Equal(Key, callerEnv["ANTHROPIC_API_KEY"]);
    }

    [Fact]
    public void AnAnthropicApiKeyEqualToTheConsoleKeyFromTheCallersEnvIsDroppedToo()
    {
        ProcessSpec spec = Subscription(Unix()).Build(MakeRun(new() { ["ANTHROPIC_API_KEY"] = Key, [ClaudeBackend.ConsoleKeyVariable] = Key }));

        Assert.Equal(["ANTHROPIC_API_KEY"], spec.RemoveEnv ?? []);
        Assert.False(spec.Env.ContainsKey("ANTHROPIC_API_KEY"));
    }

    [Fact]
    public void ADifferentAnthropicApiKeyIsLeftAloneAsBefore()
    {
        Dictionary<string, string> callerEnv = new() { ["ANTHROPIC_API_KEY"] = OtherKey };

        ProcessSpec spec = Subscription(Unix(Key)).Build(MakeRun(callerEnv));

        Assert.Null(spec.RemoveEnv);
        Assert.Equal(OtherKey, spec.Env["ANTHROPIC_API_KEY"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutAConsoleKeyTheAnthropicApiKeyIsLeftAlone(string? configured)
    {
        FakePlatform platform = Unix();
        if (configured is not null)
            platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = configured;

        ProcessSpec spec = Subscription(platform).Build(MakeRun(new() { ["ANTHROPIC_API_KEY"] = Key }));

        Assert.Null(spec.RemoveEnv);
        Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
    }

    [Fact]
    public void AnEmptyAnthropicApiKeyEqualToAnEmptyConsoleKeyIsNotAKeyAndStaysPut()
    {
        ProcessSpec spec = Subscription(Unix("")).Build(MakeRun(new() { ["ANTHROPIC_API_KEY"] = "" }));

        Assert.Null(spec.RemoveEnv);
    }

    // ---- names match as the child's OS reads them (EnvNames.Comparer) ------------------------------------------

    [Fact]
    public void OnUnixALowerCaseConsoleKeyNameIsNotTheKey()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            Console(Unix()).Build(MakeRun(new() { ["claustrum_anthropic_api_key"] = Key })));

        Assert.Contains("CLAUSTRUM_ANTHROPIC_API_KEY", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnUnixALowerCaseAnthropicApiKeyIsNeitherDroppedByTheConsoleNorBySubscription()
    {
        Dictionary<string, string> callerEnv = new() { ["anthropic_api_key"] = OtherKey };

        ProcessSpec console = Console(Unix(Key)).Build(MakeRun(callerEnv));
        ProcessSpec subscription = Subscription(Unix(OtherKey)).Build(MakeRun(callerEnv));

        Assert.Equal(OtherKey, console.Env["anthropic_api_key"]);
        Assert.Equal(Key, console.Env["ANTHROPIC_API_KEY"]);
        Assert.Equal(OtherKey, subscription.Env["anthropic_api_key"]);
        Assert.Null(subscription.RemoveEnv);
    }

    [Fact]
    public void OnWindowsADifferentlyCasedConsoleKeyIsFoundAndTheConsoleEnvHasOneOfEachCanonicalName()
    {
        Dictionary<string, string> callerEnv = new() { ["Claustrum_Anthropic_Api_Key"] = Key, ["anthropic_api_key"] = OtherKey, ["KEEP"] = "1" };

        ProcessSpec spec = Console(Windows()).Build(MakeRun(callerEnv));

        Assert.Equal(Key, spec.Env["ANTHROPIC_API_KEY"]);
        Assert.Equal(Key, spec.Env["CLAUSTRUM_ANTHROPIC_API_KEY"]);
        Assert.Single(spec.Env.Keys, name => name.Equals("ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.Single(spec.Env.Keys, name => name.Equals("CLAUSTRUM_ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("1", spec.Env["KEEP"]);
    }

    [Fact]
    public void OnWindowsADifferentlyCasedAnthropicApiKeyEqualToTheConsoleKeyIsDroppedFromTheSubscriptionChild()
    {
        ProcessSpec spec = Subscription(Windows(Key)).Build(MakeRun(new() { ["anthropic_api_key"] = Key, ["KEEP"] = "1" }));

        Assert.Equal(["ANTHROPIC_API_KEY"], spec.RemoveEnv ?? []);
        Assert.DoesNotContain(spec.Env.Keys, name => name.Equals("ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("1", spec.Env["KEEP"]);
    }

    [Fact]
    public void EnvNamesCompareExactlyOnUnixAndIgnoringCaseOnWindows()
    {
        Assert.False(EnvNames.Comparer(Unix()).Equals("path", "PATH"));
        Assert.True(EnvNames.Comparer(Windows()).Equals("path", "PATH"));
    }

    // ---- detection ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task DetectOnTheConsoleBackendNamesAMissingKeyAsAProblemWhenTheBinaryIsFoundAsync()
    {
        using StandInClaude claude = StandInClaude.Create();
        FakePlatform platform = claude.Platform;

        Doctor doctor = await Console(platform).DetectAsync(claude.Located, TestContext.Current.CancellationToken);

        Assert.True(doctor.Found);
        string problem = Assert.Single(doctor.Problems);
        Assert.Contains("CLAUSTRUM_ANTHROPIC_API_KEY is not set", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DetectOnTheConsoleBackendWithAnEmptyKeyIsTheSameProblemAsync()
    {
        using StandInClaude claude = StandInClaude.Create();
        claude.Platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = "";

        Doctor doctor = await Console(claude.Platform).DetectAsync(claude.Located, TestContext.Current.CancellationToken);

        Assert.Single(doctor.Problems);
    }

    [Fact]
    public async Task DetectOnTheConsoleBackendWithTheKeySetHasNoProblemAsync()
    {
        using StandInClaude claude = StandInClaude.Create();
        claude.Platform.EnvironmentVariables[ClaudeBackend.ConsoleKeyVariable] = Key;

        Doctor doctor = await Console(claude.Platform).DetectAsync(claude.Located, TestContext.Current.CancellationToken);

        Assert.True(doctor.Found);
        Assert.Equal("9.9.9", doctor.Version);
        Assert.Empty(doctor.Problems);
    }

    [Fact]
    public async Task DetectOnTheSubscriptionBackendNeverCaresAboutTheConsoleKeyAsync()
    {
        using StandInClaude claude = StandInClaude.Create();

        Doctor doctor = await Subscription(claude.Platform).DetectAsync(claude.Located, TestContext.Current.CancellationToken);

        Assert.True(doctor.Found);
        Assert.Empty(doctor.Problems);
    }

    [Fact]
    public async Task DetectOnTheConsoleBackendWithoutTheBinaryReportsOnlyTheMissingBinaryAsync()
    {
        FakePlatform platform = Unix();

        Doctor doctor = await Console(platform).DetectAsync(config: null, TestContext.Current.CancellationToken);

        Assert.False(doctor.Found);
        Assert.Equal(["'claude' was not found on PATH"], doctor.Problems);
    }

    // A POSIX shell script that answers `--version`: DetectAsync really spawns it, through a FakePlatform that "has" the file.
    private sealed class StandInClaude : IDisposable
    {
        private readonly string directory;

        private StandInClaude(string directory, string script)
        {
            this.directory = directory;
            Platform.Files[script] = "";
            Located = new BackendConfig(script);
        }

        public FakePlatform Platform { get; } = new() { Os = ClaustrumOs.Linux };

        public BackendConfig Located { get; }

        public static StandInClaude Create()
        {
            if (OperatingSystem.IsWindows())
                Assert.Skip("the stand-in `claude` is a POSIX shell script.");

            string directory = Directory.CreateTempSubdirectory("claustrum-claude-console-detect-").FullName;
            string script = Path.Combine(directory, "claude");
            File.WriteAllText(script, "#!/bin/sh\necho '9.9.9'\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            return new StandInClaude(directory, script);
        }

        public void Dispose() => TempTree.Delete(directory);
    }
}
