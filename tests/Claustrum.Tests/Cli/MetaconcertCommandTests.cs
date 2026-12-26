using System.Text.Json;
using Claustrum.Tests.Metaconcert.Reasoning;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Cli;

// What a person sees and what is left on disk. What the members are given and how their answers are read is Metaconcert/Reasoning/ReasoningPathTests.
public sealed class MetaconcertCommandTests : IDisposable
{
    private readonly ClaustrumCli cli = new("claustrum-metaconcert-");

    public void Dispose() => cli.Dispose();

    [Theory]
    [InlineData("no such file: none.md", "none.md")]
    [InlineData("--repo: no such folder", "plan.md", "--repo", "nowhere")]
    [InlineData("no such members folder", "plan.md", "--members", "nowhere")]
    [InlineData("--timeout must be more than 0", "plan.md", "--timeout", "0")]
    public async Task AMistakeOnTheCommandLineIsUsageAndLeavesNothingBehindAsync(string message, params string[] args)
    {
        await File.WriteAllTextAsync(Path.Combine(cli.Cwd, "plan.md"), "A plan.", TestContext.Current.CancellationToken);

        CliResult result = await cli.RunAsync(["metaconcert", "reasoning", .. args], stdin: "", pathOverride: null);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(message, result.Stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(cli.Home, "metaconcert")));
    }

    // Without `claude` it says so, writes no map and no row, and does not keep the text.
    [Fact]
    public async Task WithoutTheBackendNothingIsWrittenAndTheTextIsGoneAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(cli.Cwd, "plan.md"), "A plan about MANGO.", TestContext.Current.CancellationToken);

        CliResult result = await cli.RunAsync(["metaconcert", "reasoning", "plan.md"], stdin: "", pathOverride: PathWithGitOnly());

        Assert.Equal(3, result.ExitCode);
        Assert.Single(result.Stderr.Split('\n'), line => line.StartsWith("mc-splitter: started", StringComparison.Ordinal));
        Assert.Empty(result.Stdout);
        Assert.False(Directory.Exists(Path.Combine(cli.Home, ".metaconcert")));
        Assert.All(Directory.EnumerateFiles(cli.Home, "*", SearchOption.AllDirectories), path => Assert.DoesNotContain("MANGO", File.ReadAllText(path), StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWholeRunPrintsTheMapsPathAndTheReportAndKeepsNoTextAsync()
    {
        CliResult result = await RunWholeAsync();

        Assert.Equal(0, result.ExitCode);
        string[] lines = result.Stdout.Split('\n');
        Assert.True(File.Exists(lines[0]), lines[0]);
        Assert.Equal(["", "## Metaconcert · The library on Thursdays"], lines[1..3]);
        Assert.Contains("| text | map ", await File.ReadAllTextAsync(Path.Combine(cli.Home, ".metaconcert", "reasoning.md"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        string left = Assert.Single(Directory.EnumerateFiles(Path.Combine(cli.Home, "metaconcert"), "*", SearchOption.AllDirectories));
        Assert.Equal("receipts.jsonl", Path.GetFileName(left));
    }

    // Everybody is paid by the time these are written: what cannot be saved must not take the report with it.
    [Theory]
    [InlineData("maps", 1, "the map was not written")]
    [InlineData("reasoning.md", 0, "the row in reasoning.md was not written")]
    public async Task WhatCannotBeSavedDoesNotTakeTheReportWithItAsync(string inTheWay, int exitCode, string warning)
    {
        string folder = Directory.CreateDirectory(Path.Combine(cli.Home, ".metaconcert")).FullName;
        if (inTheWay == "maps")
            await File.WriteAllTextAsync(Path.Combine(folder, inTheWay), "", TestContext.Current.CancellationToken);
        else
            Directory.CreateDirectory(Path.Combine(folder, inTheWay));

        CliResult result = await RunWholeAsync();

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains("\n## Metaconcert · The library on Thursdays\n", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(warning, result.Stderr, StringComparison.Ordinal);
    }

    // A `claude` that knows which member it is by the folder of the prompt it is given, and prints that member's scripted answer.
    private async Task<CliResult> RunWholeAsync()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("the stand-in for claude is a shell script.");

        string answers = Directory.CreateDirectory(Path.Combine(cli.Cwd, "answers")).FullName;
        foreach ((string member, string?[] scripted) in new ScriptedMembers().Answers)
        {
            await File.WriteAllTextAsync(
                Path.Combine(answers, member),
                $$"""
                {"type":"system","subtype":"init","claude_code_version":"2.1.358","tools":[],"mcp_servers":[],"plugins":[]}
                {"type":"result","subtype":"success","is_error":false,"total_cost_usd":0.01,"result":"{{JsonEncodedText.Encode(scripted[0]?.ReplaceLineEndings("\n") ?? "")}}"}

                """,
                TestContext.Current.CancellationToken);
        }

        string claude = Path.Combine(cli.Cwd, "claude");
        await File.WriteAllTextAsync(claude, $"#!/bin/sh\ncat > /dev/null\ncase \"$*\" in\n{string.Concat(Directory.EnumerateFiles(answers).Select(path => $"  *-{Path.GetFileName(path)}/*) cat '{path}' ;;\n"))}esac\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(claude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        cli.WriteUserConfig($$"""{ "backends": { "claude": { "path": "{{claude}}" } } }""");
        await File.WriteAllTextAsync(Path.Combine(cli.Cwd, "plan.md"), "A plan about MANGO.", TestContext.Current.CancellationToken);
        return await cli.RunAsync(["metaconcert", "reasoning", "plan.md"], stdin: "", pathOverride: null);
    }

    // A configured path that does not exist falls back to PATH, so only a PATH without `claude` keeps a developer's real one out of this test.
    private string PathWithGitOnly()
    {
        string name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        string git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(folder => Path.Combine(folder, name)).First(File.Exists);
        string only = Directory.CreateDirectory(Path.Combine(cli.Cwd, "git-only")).FullName;
        TestLinks.Create(Path.Combine(only, name), git);
        return only;
    }
}
