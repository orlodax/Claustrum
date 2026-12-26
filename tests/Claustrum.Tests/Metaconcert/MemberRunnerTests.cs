using System.Text.Json;
using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Process;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert;

public sealed class MemberRunnerTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("claustrum-home-").FullName;
    private readonly HomeRedirectPlatform platform;
    private readonly RunFolder folder;

    public MemberRunnerTests()
    {
        platform = new HomeRedirectPlatform(home);
        folder = RunFolder.Create(platform);
    }

    public void Dispose() => TempTree.Delete(home);

    // Answers as the `claude` backend with a fixed text, and keeps what it was asked and which files its room held when it was.
    private sealed class AnsweringBackend(string answer, bool isError = false) : IBackend
    {
        private readonly FakeBackend inner = FakeBackend.RepliesOk("claude", 0.02m);

        public string Name => inner.Name;

        public bool CanSeal => true;

        public ResolvedRun? LastRun { get; private set; }

        public string[] Room { get; private set; } = [];

        public Task<Doctor> DetectAsync(BackendConfig? config, CancellationToken cancellationToken) => inner.DetectAsync(config, cancellationToken);

        public ProcessSpec Build(ResolvedRun run)
        {
            LastRun = run;
            Room = [.. Directory.EnumerateFileSystemEntries(run.Cwd).Select(path => Path.GetFileName(path))];
            return inner.Build(run);
        }

        public ParsedOutput Parse(string stdout, string stderr, int exitCode) => new(answer, null, 0.02m, null, [], null, isError);
    }

    private MemberRunner RunnerOn(IBackend backend) => new(new Runner(platform, new BackendRegistry([backend]), new ProcessRunner(platform)), folder);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AMembersAnswerBecomesPiecesAndTheHeldOneIsSetApartAsync()
    {
        folder.Pieces.KeepFile("source", await SourceAsync());
        AnsweringBackend backend = new("### PROBLEM\nThe need.\n### IDEA\n1. Sell.\n### QUARANTINE\nA hunch.\n### LEAK CHECK\nCLEAR");

        MemberAnswer answer = await RunnerOn(backend).RunAsync(TestMembers.Splitting(), [], workingDirectory: null, Cancellation);

        Assert.True(answer.Succeeded, answer.Error);
        Assert.Equal("The need.", folder.Pieces.Find("problem"));
        Assert.Null(folder.Pieces.Find("quarantine"));
        Assert.Equal("A hunch.", folder.Pieces.Held()["quarantine"]);

        // The room holds the file under the piece's name: the original's gives the idea away.
        Assert.Equal(["source.md"], backend.Room);
        Assert.Equal($"<source>\n{Path.Combine(backend.LastRun!.Cwd, "source.md")}\n</source>\n\n", backend.LastRun.Brief);
        Assert.Equal(["Read"], backend.LastRun.Role.Sealed?.Tools ?? []);
    }

    [Fact]
    public async Task TheReceiptHoldsNamesAndSizesAndNoTextAsync()
    {
        folder.Pieces.Keep("problem", "The private need.");
        AnsweringBackend backend = new("### FINDINGS\nA private finding.");

        await RunnerOn(backend).RunAsync(TestMembers.Parse(), [], workingDirectory: null, Cancellation);

        string line = Assert.Single(await File.ReadAllLinesAsync(folder.Receipts, Cancellation));
        Assert.DoesNotContain("private", line, StringComparison.Ordinal);
        JsonElement receipt = JsonDocument.Parse(line).RootElement;
        Assert.Equal("mc-test", receipt.GetProperty("member").GetString());
        Assert.Equal("problem", receipt.GetProperty("sent")[0].GetProperty("name").GetString());
        Assert.Equal(17, receipt.GetProperty("sent")[0].GetProperty("bytes").GetInt64());
        Assert.Equal("findings", receipt.GetProperty("produced")[0].GetString());
    }

    [Fact]
    public async Task APassageOfAHeldPieceStopsTheMemberBeforeItStartsAsync()
    {
        folder.Pieces.Keep("quarantine", "The lock expires before the second upload has finished writing.");
        folder.Pieces.Keep("problem", "Uploads hang: the lock expires before the second upload has finished writing.");
        AnsweringBackend backend = new("x");

        MetaconcertException stop = await Assert.ThrowsAsync<MetaconcertException>(() => RunnerOn(backend).RunAsync(TestMembers.Parse(), [], workingDirectory: null, Cancellation));

        Assert.Equal("mc-test was not started: its message repeats a passage of quarantine in problem", stop.Message);
        Assert.Null(backend.LastRun);
    }

    [Fact]
    public async Task AFailedMemberLeavesNoPieceAsync()
    {
        folder.Pieces.Keep("problem", "The need.");

        MemberAnswer answer = await RunnerOn(new AnsweringBackend("### FINDINGS\nhalf", isError: true)).RunAsync(TestMembers.Parse(), [], workingDirectory: null, Cancellation);

        Assert.False(answer.Succeeded);
        Assert.Null(folder.Pieces.Find("findings"));
        Assert.Equal(["findings"], answer.Receipt.Missing);
    }

    [Fact]
    public async Task AnAnswerThatCannotBeCutIsPaidForAndGivesNoPieceAsync()
    {
        folder.Pieces.KeepFile("source", await SourceAsync());

        MemberAnswer answer = await RunnerOn(new AnsweringBackend("### PROBLEM\na\n### IDEA\nb\n### IDEA\nc")).RunAsync(TestMembers.Splitting(), [], workingDirectory: null, Cancellation);

        Assert.False(answer.Succeeded);
        Assert.Contains("wrote the section IDEA twice", answer.Error, StringComparison.Ordinal);
        Assert.Null(folder.Pieces.Find("problem"));
        Assert.Equal(0.02m, answer.Receipt.CostUsd);
        Assert.Single(await File.ReadAllLinesAsync(folder.Receipts, Cancellation));
    }

    private async Task<string> SourceAsync()
    {
        string source = Path.Combine(home, "why-we-should-sell-the-shop.md");
        await File.WriteAllTextAsync(source, "the source", Cancellation);
        return source;
    }

    // The splitter runs again on a conversation that went on: what the first split said and the second does not must not be sent as if it did.
    [Fact]
    public async Task ASecondRunLeavesNothingOfTheFirstAsync()
    {
        folder.Pieces.KeepFile("source", await SourceAsync());
        await RunnerOn(new AnsweringBackend("### PROBLEM\na\n### IDEA\nb\n### REASONS\nc")).RunAsync(TestMembers.Dividing(), [], workingDirectory: null, Cancellation);

        await RunnerOn(new AnsweringBackend("### PROBLEM\nnew\n### IDEA\nNO IDEA")).RunAsync(TestMembers.Dividing(), [], workingDirectory: null, Cancellation);
        Assert.Equal("new", folder.Pieces.Find("problem"));
        Assert.Null(folder.Pieces.Find("reasons"));

        await RunnerOn(new AnsweringBackend("x", isError: true)).RunAsync(TestMembers.Dividing(), [], workingDirectory: null, Cancellation);
        Assert.Null(folder.Pieces.Find("problem"));

        // One that never started has no answer to put in its place: what is there stays.
        folder.Pieces.Keep("problem", "kept");
        MemberAnswer absent = await RunnerOn(FakeBackend.RepliesOk("another", 0m)).RunAsync(TestMembers.Dividing(), [], workingDirectory: null, Cancellation);
        Assert.False(absent.Succeeded);
        Assert.Equal("kept", folder.Pieces.Find("problem"));
        Assert.Equal(4, (await File.ReadAllLinesAsync(folder.Receipts, Cancellation)).Length);
    }

    [Fact]
    public async Task AMemberWithAShellWorksInARepositoryAndLeavesItsHistoryAloneAsync()
    {
        MemberFile commanding = TestMembers.Parse(tools: "Read, Bash");
        folder.Pieces.Keep("problem", "The need.");
        AnsweringBackend backend = new("done");

        MetaconcertException refusal = await Assert.ThrowsAsync<MetaconcertException>(() => RunnerOn(backend).RunAsync(commanding, [], workingDirectory: null, Cancellation));
        Assert.Contains("needs a repository to work in", refusal.Message, StringComparison.Ordinal);

        await RunnerOn(backend).RunAsync(commanding, [], workingDirectory: home, Cancellation);
        Assert.Contains("git push", backend.LastRun?.Role.Permission.Deny ?? []);
        Assert.Contains("git commit", backend.LastRun?.Role.Permission.Deny ?? []);
    }

    // An answer about Claustrum may quote its report block: that is text, and asks nobody anything.
    [Fact]
    public async Task AQuotedReportBlockIsPartOfTheAnswerAsync()
    {
        folder.Pieces.Keep("problem", "The need.");
        const string Quoting = "One finding.\n```claustrum-report\n{\"status\":\"needs_input\",\"questions\":[]}\n```";

        MemberAnswer answer = await RunnerOn(new AnsweringBackend(Quoting)).RunAsync(TestMembers.Parse(), [], workingDirectory: null, Cancellation);

        Assert.True(answer.Succeeded, answer.Error);
        Assert.Equal(Quoting, folder.Pieces.Find("findings"));
    }

    [Fact]
    public void AMembersNameIsNeverAPath() => Assert.Throws<MetaconcertException>(() => folder.Next("a/../../outside"));

    [Fact]
    public async Task AMemberInARepositoryIsNotHandedAFileItCouldNotReadAsync()
    {
        folder.Pieces.KeepFile("source", await SourceAsync());

        MetaconcertException refusal = await Assert.ThrowsAsync<MetaconcertException>(
            () => RunnerOn(new AnsweringBackend("x")).RunAsync(TestMembers.Splitting(), [], workingDirectory: home, Cancellation));

        Assert.Contains("cannot be given a file of its own", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheOwnerCanOpenTheRunFolder()
    {
        Assert.StartsWith(Path.Combine(home, ".claustrum", "metaconcert"), folder.Path, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder.Path));
    }
}
