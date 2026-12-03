using System.Text.Json;
using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Model;
using Claustrum.Core.Process;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests;

// #159 at Runner level: the credential the harness said it used (ParsedOutput.AuthSource) and the warnings the backend's Parse found land in the receipt,
// in result.json too; and a claude-console run with no key is refused before anything is spawned. The scripted backend runs a real `exit 0`.
public sealed class RunnerAuthSourceTests : IDisposable
{
    private readonly string homeDir = Directory.CreateTempSubdirectory("claustrum-home-").FullName;
    private readonly string cwd = Directory.CreateTempSubdirectory("claustrum-cwd-").FullName;

    public void Dispose()
    {
        TempTree.Delete(homeDir);
        TempTree.Delete(cwd);
    }

    private async Task<RunResult> RunAsync(IBackend backend, string backendName, Dictionary<string, string>? env = null)
    {
        HomeRedirectPlatform platform = new(homeDir);
        Runner runner = new(platform, new BackendRegistry([backend]), new ProcessRunner(platform));
        RunRequest request = new(
            Role: "builder", Brief: "do it", BriefFile: null, Cwd: cwd, Backend: null, Model: null, Effort: null,
            Permission: null, BudgetUsd: null, Timeout: null, ResumeSession: null,
            AttachFiles: [], Env: env ?? [], Stream: false);
        ResolvedRole role = new("builder", "system prompt", backendName, "sonnet", "high", new PermissionPolicy(PermissionLevel.EditShell, []), Blind: false, HasReport: false);

        return await runner.RunAsync(request, role, new RunOptions(DiffByteCapBytes: 200_000), TestContext.Current.CancellationToken);
    }

    private static JsonElement ResultJsonOf(RunResult result)
    {
        string path = Path.Combine(Path.GetDirectoryName(result.LogPath) ?? "", "result.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    private static ScriptedBackend Exit0(ParsedOutput parsed) => ScriptedBackend.Shell("exit 0", "exit 0", parsed);

    [Fact]
    public async Task TheAuthSourceAndTheParseWarningsReachTheReceiptAndResultJsonAsync()
    {
        ParsedOutput parsed = new("ok", "ses_1", 0.01m, null, [], null, false, AuthSource: "none", Warnings: ["claude-console: the run did not use the Console key"]);

        RunResult result = await RunAsync(Exit0(parsed), "scripted");

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal("none", result.AuthSource);
        Assert.Contains("claude-console: the run did not use the Console key", result.Warnings);

        JsonElement onDisk = ResultJsonOf(result);
        Assert.Equal("none", onDisk.GetProperty("auth_source").GetString());
        Assert.Contains(onDisk.GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == "claude-console: the run did not use the Console key");
    }

    [Fact]
    public async Task ABackendThatSaysNothingLeavesAuthSourceNullAndAddsNoWarningAsync()
    {
        ParsedOutput parsed = new("ok", "ses_1", 0.01m, null, [], null, false);

        RunResult result = await RunAsync(Exit0(parsed), "scripted");

        Assert.Null(result.AuthSource);
        Assert.Empty(result.Warnings);
        JsonElement onDisk = ResultJsonOf(result);
        Assert.True(!onDisk.TryGetProperty("auth_source", out JsonElement value) || value.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task AConsoleRunWithNoKeyIsRefusedBeforeAnythingIsSpawnedAsync()
    {
        // The caller's own empty value is the explicit "no key", so the answer does not depend on the machine running the suite.
        ClaudeBackend backend = new(new HomeRedirectPlatform(homeDir), console: true);

        RunResult result = await RunAsync(backend, "claude-console", new() { [ClaudeBackend.ConsoleKeyVariable] = "", ["ANTHROPIC_API_KEY"] = "sk-ant-api03-bogus-caller" });

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("CLAUSTRUM_ANTHROPIC_API_KEY", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-ant-api03-bogus-caller", result.Error, StringComparison.Ordinal);
        Assert.Equal(-1, result.ExitCode);
        Assert.Null(result.AuthSource);
    }
}
