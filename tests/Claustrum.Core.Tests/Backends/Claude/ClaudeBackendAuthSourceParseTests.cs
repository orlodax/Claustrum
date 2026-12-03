using Claustrum.Core.Backends;
using Claustrum.Core.Backends.Claude;

namespace Claustrum.Core.Tests.Backends.Claude;

// #159: the receipt's `auth_source` is the `apiKeySource` of the stream's `system/init` line. The recorded stream (success.jsonl, 2.1.269) says "none"; the other
// values are that same recording with the one field swapped, so everything else about the line stays as claude wrote it.
public sealed class ClaudeBackendAuthSourceParseTests
{
    private const string InitNone = "\"apiKeySource\":\"none\"";

    private readonly ClaudeBackend subscription = new(platform: null!); // Parse never touches IPlatform.
    private readonly ClaudeBackend console = new(platform: null!, console: true);

    private static string Recorded() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "claude", "success.jsonl"));

    private static string WithSource(string source) => Recorded().Replace(InitNone, $"\"apiKeySource\":\"{source}\"", StringComparison.Ordinal);

    [Theory]
    [InlineData("ANTHROPIC_API_KEY")]
    [InlineData("none")]
    [InlineData("apiKeyHelper")]
    public void TheInitLinesApiKeySourceIsTheAuthSource(string source)
    {
        ParsedOutput parsed = subscription.Parse(WithSource(source), stderr: "", exitCode: 0);

        Assert.Equal(source, parsed.AuthSource);
        Assert.Equal("pong", parsed.FinalMessage);
    }

    [Fact]
    public void AStreamWithNoInitLineHasNoAuthSource()
    {
        string withoutInit = string.Join('\n', Recorded().Split('\n').Skip(1));

        ParsedOutput parsed = subscription.Parse(withoutInit, stderr: "", exitCode: 0);

        Assert.Null(parsed.AuthSource);
        Assert.Equal("pong", parsed.FinalMessage);
    }

    [Fact]
    public void AnInitLineWithoutTheFieldHasNoAuthSource()
    {
        ParsedOutput parsed = subscription.Parse(Recorded().Replace($"{InitNone},", "", StringComparison.Ordinal), stderr: "", exitCode: 0);

        Assert.Null(parsed.AuthSource);
    }

    [Fact]
    public void TheSingleDocumentJsonFormHasNoAuthSource()
    {
        string stdout = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "claude", "success.json"));

        Assert.Null(subscription.Parse(stdout, stderr: "", exitCode: 0).AuthSource);
        Assert.Null(console.Parse(stdout, stderr: "", exitCode: 0).AuthSource);
    }

    // A stream cut right after init (a timeout or a kill) still says whose money it was spending.
    [Fact]
    public void AKilledRunWhoseStreamStopsAfterInitStillReportsTheAuthSource()
    {
        string cut = WithSource("ANTHROPIC_API_KEY").Split('\n')[0];

        ParsedOutput parsed = subscription.Parse(cut, stderr: "", exitCode: 137);

        Assert.Equal("ANTHROPIC_API_KEY", parsed.AuthSource);
        Assert.True(parsed.IsError);
        Assert.Null(parsed.CostUsd);
    }

    [Fact]
    public void TheFirstInitLineDecidesWhenAStreamHasSeveral()
    {
        string first = WithSource("ANTHROPIC_API_KEY").Split('\n')[0];
        string second = Recorded().Split('\n')[0];

        ParsedOutput parsed = subscription.Parse(first + "\n" + second, stderr: "", exitCode: 137);

        Assert.Equal("ANTHROPIC_API_KEY", parsed.AuthSource);
    }

    // ---- the console backend's warning -------------------------------------------------------------------------

    [Theory]
    [InlineData("none")]
    [InlineData("apiKeyHelper")]
    public void AConsoleRunThatDidNotUseTheKeyGetsExactlyOneWarningNamingTheSource(string source)
    {
        ParsedOutput parsed = console.Parse(WithSource(source), stderr: "", exitCode: 0);

        string warning = Assert.Single(parsed.Warnings!);
        Assert.Contains($"apiKeySource '{source}'", warning, StringComparison.Ordinal);
        Assert.Contains("claude-console", warning, StringComparison.Ordinal);
        Assert.Contains("CLAUSTRUM_ANTHROPIC_API_KEY", warning, StringComparison.Ordinal);
        Assert.Equal(source, parsed.AuthSource);
    }

    [Fact]
    public void AConsoleRunThatUsedTheKeyHasNoWarning()
    {
        ParsedOutput parsed = console.Parse(WithSource("ANTHROPIC_API_KEY"), stderr: "", exitCode: 0);

        Assert.Null(parsed.Warnings);
        Assert.Equal("ANTHROPIC_API_KEY", parsed.AuthSource);
    }

    [Fact]
    public void AConsoleRunWhoseStreamNeverReachedInitHasNoWarning()
    {
        ParsedOutput parsed = console.Parse("", stderr: "boom", exitCode: 1);

        Assert.Null(parsed.AuthSource);
        Assert.Null(parsed.Warnings);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("apiKeyHelper")]
    [InlineData("ANTHROPIC_API_KEY")]
    public void TheSubscriptionBackendNeverWarns(string source)
    {
        Assert.Null(subscription.Parse(WithSource(source), stderr: "", exitCode: 0).Warnings);
    }
}
