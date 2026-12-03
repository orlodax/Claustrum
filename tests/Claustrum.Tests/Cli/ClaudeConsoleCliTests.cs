using System.Text.Json;
using Claustrum.Cli;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Cli;

// #159 through the built binary: `backends doctor claude-console` reports a missing CLAUSTRUM_ANTHROPIC_API_KEY as a problem (so `--probe` pays nothing), its `auth:` line says
// present / not set and never prints the key, and `claude-console:<model>` is accepted as an alias target. PATH holds a stand-in `claude` (a POSIX script that answers
// `--version` and logs its argv), so "binary found" is true without any real claude; the key values are bogus strings.
public sealed class ClaudeConsoleCliTests : IDisposable
{
    private const string BogusKey = "sk-ant-api03-bogus-never-printed";

    private readonly ClaustrumCli cli = new();
    private readonly string bin;
    private readonly string argvLog;

    public ClaudeConsoleCliTests()
    {
        bin = Directory.CreateDirectory(Path.Combine(cli.Home, "bin")).FullName;
        argvLog = Path.Combine(cli.Home, "claude-argv.log");
    }

    public void Dispose() => cli.Dispose();

    private void InstallStandInClaude()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("the stand-in `claude` is a POSIX shell script.");

        string script = Path.Combine(bin, "claude");
        File.WriteAllText(script, $"#!/bin/sh\necho \"$*\" >> '{argvLog}'\necho '9.9.9'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private Task<CliResult> DoctorAsync(string backend, string? key, bool probeEnabled = false, bool probeFlag = true)
    {
        Dictionary<string, string?> env = new() { ["CLAUSTRUM_ANTHROPIC_API_KEY"] = key };
        if (probeEnabled)
            env["CLAUSTRUM_SKIP_PROBE"] = null;

        string[] args = probeFlag ? ["backends", "doctor", backend, "--probe"] : ["backends", "doctor", backend];
        return cli.RunAsync(args, "", bin, env);
    }

    [Fact]
    public async Task WithTheKeyMissingTheDoctorNamesTheProblemAndTheProbePaysNothingAsync()
    {
        InstallStandInClaude();

        CliResult result = await DoctorAsync("claude-console", key: null, probeEnabled: true);

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        Assert.Contains("found:   True", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("problem: CLAUSTRUM_ANTHROPIC_API_KEY is not set", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("auth:    not set (this backend never falls back to a login)", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("probe:   skipped (CLAUSTRUM_ANTHROPIC_API_KEY is not set", result.Stdout, StringComparison.Ordinal);
        Assert.Equal(["--version"], (await File.ReadAllLinesAsync(argvLog, TestContext.Current.CancellationToken)).Select(line => line.Trim()));
    }

    [Fact]
    public async Task AnEmptyKeyCountsAsMissingAsync()
    {
        InstallStandInClaude();

        CliResult result = await DoctorAsync("claude-console", key: "");

        Assert.Contains("problem: CLAUSTRUM_ANTHROPIC_API_KEY is not set", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("auth:    not set", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheKeySetThereIsNoProblemAndTheAuthLineSaysPresentWithoutPrintingItAsync()
    {
        InstallStandInClaude();

        CliResult result = await DoctorAsync("claude-console", BogusKey);

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        Assert.Contains("found:   True", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("problem:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("auth:    present (CLAUSTRUM_ANTHROPIC_API_KEY set)", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(BogusKey, result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(BogusKey, result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSubscriptionBackendHasNoSuchProblemAndNoConsoleAuthLineAsync()
    {
        InstallStandInClaude();

        CliResult result = await DoctorAsync("claude", key: null);

        Assert.Contains("found:   True", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("problem:", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUSTRUM_ANTHROPIC_API_KEY", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("never falls back", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BothClaudeBackendsAreListedByTheBareDoctorAndTheConsoleOneIsDetectedWithoutTheBinaryAsync()
    {
        CliResult result = await cli.RunAsync(["backends", "doctor", "claude-console"], "", bin, new Dictionary<string, string?> { ["CLAUSTRUM_ANTHROPIC_API_KEY"] = BogusKey });

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        Assert.Contains("claude-console:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("found:   False", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("problem: 'claude' was not found on PATH", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUSTRUM_ANTHROPIC_API_KEY is not set", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClaudeConsoleAliasTargetIsAcceptedAndWrittenToTheUserConfigAsync()
    {
        string answers = Path.Combine(cli.Cwd, "answers.json");
        File.WriteAllText(answers, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["frontier-reasoning"] = "claude:opus",
            ["frontier-coding"] = "claude-console:opus",
            ["standard-coding"] = "claude-console:sonnet",
            ["cheap-coding"] = "claude:haiku",
            ["fast"] = "claude:haiku",
        }));

        CliResult result = await cli.RunAsync(["init", "--answers", answers], "", null);

        Assert.Equal(ExitCodes.Ok, result.ExitCode);
        using JsonDocument config = JsonDocument.Parse(File.ReadAllText(cli.UserConfigPath));
        Assert.Equal("claude-console:sonnet", config.RootElement.GetProperty("models").GetProperty("standard-coding").GetString());
        Assert.Equal("claude-console:opus", config.RootElement.GetProperty("models").GetProperty("frontier-coding").GetString());
    }
}
