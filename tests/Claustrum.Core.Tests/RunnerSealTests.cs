using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Model;
using Claustrum.Core.Process;
using Claustrum.Core.Tests.Testing;

namespace Claustrum.Core.Tests;

public sealed class RunnerSealTests : IDisposable
{
    private readonly string homeDir = Directory.CreateTempSubdirectory("claustrum-home-").FullName;
    private readonly string cwd = Directory.CreateTempSubdirectory("claustrum-cwd-").FullName;

    public void Dispose()
    {
        TempTree.Delete(homeDir);
        TempTree.Delete(cwd);
    }

    private sealed class SealingBackend(bool canSeal, string? breach) : IBackend
    {
        private readonly ScriptedBackend inner = ScriptedBackend.Success();

        public string Name => inner.Name;

        public bool CanSeal => canSeal;

        public ResolvedRun? LastRun => inner.LastRun;

        public string? SealBreach(string stdout, SealedStart seal) => breach;

        public Task<Doctor> DetectAsync(BackendConfig? config, CancellationToken cancellationToken) => inner.DetectAsync(config, cancellationToken);

        public ProcessSpec Build(ResolvedRun run) => inner.Build(run);

        public ParsedOutput Parse(string stdout, string stderr, int exitCode) => new("the answer", null, null, null, [], null, IsError: false);
    }

    private static readonly ResolvedRole sealedRole = new(
        "mc-x", "system prompt", "scripted", "opus", "", new PermissionPolicy(PermissionLevel.ReadOnly, []), Blind: false, HasReport: false, Sealed: new SealedStart(["Read"]));

    private async Task<RunResult> RunAsync(SealingBackend backend, ResolvedRole? role = null, string? resume = null, string[]? readDirs = null, string[]? attached = null)
    {
        HomeRedirectPlatform platform = new(homeDir);
        Runner runner = new(platform, new BackendRegistry([backend]), new ProcessRunner(platform));
        RunRequest request = new(
            Role: "mc-x", Brief: "only this", BriefFile: null, Cwd: cwd, Backend: null, Model: null, Effort: null,
            Permission: null, BudgetUsd: null, Timeout: null, ResumeSession: resume, AttachFiles: attached ?? [], Env: [], Stream: false);
        foreach (string path in attached ?? [])
            await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);
        return await runner.RunAsync(request, role ?? sealedRole, new RunOptions(DiffByteCapBytes: 0, ReadDirs: readDirs), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASealedRoleGetsItsBriefWithNothingAddedAsync()
    {
        SealingBackend backend = new(canSeal: true, breach: null);

        RunResult result = await RunAsync(backend);

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal("only this", backend.LastRun?.Brief);
    }

    [Fact]
    public async Task ABackendThatCannotSealIsRefusedBeforeAnythingStartsAsync()
    {
        SealingBackend backend = new(canSeal: false, breach: null);

        RunResult result = await RunAsync(backend);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("backend 'scripted' cannot start a sealed role: what else it hands a run was never measured", result.Error);
        Assert.Null(backend.LastRun);
    }

    [Fact]
    public async Task WhatWouldOpenTheSealIsRefusedByNameAsync()
    {
        SealingBackend backend = new(canSeal: true, breach: null);

        RunResult result = await RunAsync(backend, sealedRole with { AgentName = "builder", UserMcp = true }, resume: "ses_1", readDirs: [homeDir]);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("a sealed role cannot be given an installed agent or the user's MCP servers or read dirs or an earlier session", result.Error);
        Assert.Null(backend.LastRun);
    }

    [Fact]
    public async Task WhatWouldAddToTheBriefIsRefusedTooAsync()
    {
        SealingBackend backend = new(canSeal: true, breach: null);

        RunResult result = await RunAsync(backend, sealedRole with { HasReport = true }, attached: [Path.Combine(cwd, "a.md")]);

        Assert.Equal("a sealed role cannot be given attached files or a report to fill in", result.Error);
        Assert.Null(backend.LastRun);
    }

    [Fact]
    public async Task ABreachFailsARunThatOtherwiseEndedWellAsync()
    {
        RunResult result = await RunAsync(new SealingBackend(canSeal: true, breach: "the seal did not hold"));

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal("the seal did not hold", result.Error);
    }
}
