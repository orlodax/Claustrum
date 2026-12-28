using Claustrum.Core.Live;
using Claustrum.Core.Model;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Live;

// NOTES.md "A question nobody answers": every way a run can end around an open question, through the real Runner and a fake claude.
// The plain cases (the reply window passes, a reply timeout of 0) are in LiveEngineTests.
public sealed class UnansweredQuestionTests
{
    private const string NotJson = """{"status": "needs_input", "questions": [{"key": "db", "prompt": "sqlite or postgres?" """;

    private const string UnparsedWarning = "cut off or not valid JSON: the whole last message is taken as the question";

    // One raw event before the closing `result`, which makes a one-shot script end a real turn and then exit without waiting for stdin to close.
    private const string AnyEvent = /*lang=json,strict*/ """{"type":"system","subtype":"init"}""";

    private static FakeClaudeScript Conversation(params FakeClaudeTurn[] turns) => new() { Turns = turns };

    private static void AssertAsked(RunResult result, string prompt)
    {
        Assert.Equal(RunStatus.NeedsInput, result.Status);
        ReportQuestion question = Assert.Single(result.Questions ?? []);
        Assert.Equal(("q1", prompt, true), (question.Key, question.Prompt, question.AllowFreeForm));
        Assert.Empty(question.Options);
    }

    // ---- a reply that is already there ------------------------------------------------------------------------------------------

    // The message is dropped while the turn's `assistant` line is being read, so it is in inbox/ when the `result` that ends the turn arrives.
    [Fact]
    public async Task WithNoReplyWindowAMessageAlreadyInTheInboxIsTheReplyAndTheSessionGoesOnAsync()
    {
        using LiveJobHarness job = new(Conversation(FakeClaudeTurn.Ask("which database?"), FakeClaudeTurn.Report("used it", "ready", echoReply: true)));
        bool said = false;
        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(replyTimeoutSeconds: 0, onStreamLine: line =>
        {
            if (said || !line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal))
                return;

            said = true;
            job.Say("postgres");
        }));

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Null(result.Questions);
        Assert.Contains("ready you said: postgres", result.FinalMessage, StringComparison.Ordinal);
        ConversationEntry[] entries = job.Conversation();
        Assert.Equal([ConversationKind.Question, ConversationKind.Reply, ConversationKind.Message], entries.Select(entry => entry.Kind));
        Assert.Equal("postgres", entries[1].Text);
    }

    // ---- the process goes first ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public async Task AProcessThatExitsWhileItsQuestionIsOpenEndsNeedsInputNotSuccessAsync(int replyTimeoutSeconds)
    {
        using LiveJobHarness job = new(new FakeClaudeScript { StreamLines = [AnyEvent], SessionId = "gone" });

        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(replyTimeoutSeconds: replyTimeoutSeconds));

        AssertAsked(result, "done");
        Assert.Equal("gone", result.SessionId);
        Assert.Equal(LiveStatus.Done, job.State()?.State);
        Assert.Equal(ConversationKind.Question, job.Conversation()[0].Kind);
    }

    [Fact]
    public async Task ACancelWhileAQuestionIsOpenStaysCancelledAsync()
    {
        using LiveJobHarness job = new(Conversation(FakeClaudeTurn.Ask("anyone?")));
        using CancellationTokenSource cancel = new();
        Task<RunResult> run = job.StartAsync(cancel: cancel.Token);
        await job.WaitForQuestionAsync();

        await cancel.CancelAsync();
        RunResult result = await LiveJobHarness.FinishedAsync(run);

        Assert.Equal(RunStatus.Cancelled, result.Status);
        Assert.Null(result.Questions);
    }

    // The clock stops while a question is open, so a timeout meets one only when it fires just before the question is read. Holding the reader
    // on the line before the turn's end past the limit makes that happen every time.
    [Fact]
    public async Task ATimeoutThatFiresJustBeforeTheQuestionIsReadStaysATimeoutAsync()
    {
        using LiveJobHarness job = new(Conversation(FakeClaudeTurn.Ask("anyone?")));
        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(timeout: TimeSpan.FromSeconds(1), onStreamLine: line =>
        {
            if (line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal))
                Thread.Sleep(TimeSpan.FromSeconds(2.5));
        }));

        Assert.Contains(job.Conversation(), entry => entry is { Kind: ConversationKind.Question, Text: "anyone?" });
        Assert.Equal(RunStatus.Timeout, result.Status);
        Assert.Null(result.Questions);
    }

    // ---- a stop asked from outside ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AStopRequestEndsAWaitingJobOnItsQuestionLongBeforeTheReplyWindowAsync()
    {
        using LiveJobHarness job = new(Conversation(FakeClaudeTurn.Ask("which database?"), FakeClaudeTurn.Report("decided alone")));
        Task<RunResult> run = job.StartAsync(replyTimeoutSeconds: 600);
        await job.WaitForQuestionAsync();

        job.RequestStop();
        RunResult result = await LiveJobHarness.FinishedAsync(run);

        AssertAsked(result, "which database?");
        Assert.Single(job.Input());
        Assert.Equal([ConversationKind.Question, ConversationKind.Notice], job.Conversation().Select(entry => entry.Kind));
    }

    // Read while the role works, a stop is spent: it reaches neither the role nor the conversation, and the next question still waits for its human.
    [Fact]
    public async Task AStopRequestWithNoQuestionOpenIsIgnoredAndTheNextQuestionStillWaitsAsync()
    {
        using LiveJobHarness job = new(Conversation(new FakeClaudeTurn("which database?", ReadMidTurn: 1), FakeClaudeTurn.Report("used it")));
        Task<RunResult> run = job.StartAsync();
        await LiveJobHarness.WaitUntilAsync(() => job.Input().Length == 1, "the role to start its turn");

        job.RequestStop();
        await LiveJobHarness.WaitUntilAsync(() => Directory.GetFiles(job.InboxDirectory).Length == 0, "the stop to be read");
        Assert.Empty(job.Conversation());
        Assert.Single(job.Input());

        job.Say("go on");
        await job.WaitForQuestionAsync();
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted, "a stop read before the question ended the job on it");
        job.Say("sqlite");
        RunResult result = await LiveJobHarness.FinishedAsync(run);

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(3, job.Input().Length);
        Assert.DoesNotContain(job.Conversation(), entry => entry.Kind == ConversationKind.Notice);
    }

    // ---- a report that is not JSON --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReportThatSaysNeedsInputButIsNotJsonIsAQuestionWithTheWholeMessageAndAWarningAsync(bool live)
    {
        using LiveJobHarness job = new(live ? Conversation(new FakeClaudeTurn("I need a choice", ReportJson: NotJson)) : new FakeClaudeScript { ReportJson = NotJson });

        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(live: live));

        Assert.Equal(ReportStatus.Unparsed, result.ReportStatus);
        AssertAsked(result, result.FinalMessage.Trim());
        Assert.Contains("sqlite or postgres?", result.Questions?[0].Prompt, StringComparison.Ordinal);
        Assert.StartsWith(live ? "I need a choice" : "done", result.Questions?[0].Prompt, StringComparison.Ordinal);
        Assert.Single(result.Warnings, warning => warning.Contains(UnparsedWarning, StringComparison.Ordinal));
    }

    // Without a live session nothing else notices: the extractor sees no report at all, and this ended `success` with the question lost.
    [Fact]
    public async Task AReportCutOffBeforeItsFenceClosesIsAQuestionInARunWithNoLiveSessionAsync()
    {
        using LiveJobHarness job = new(new FakeClaudeScript { ReportJson = NotJson, ReportCutOff = true });

        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(live: false));

        Assert.Equal(ReportStatus.Missing, result.ReportStatus);
        AssertAsked(result, result.FinalMessage.Trim());
        Assert.Single(result.Warnings, warning => warning.Contains(UnparsedWarning, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, NotJson)]
    [InlineData(false, """{"status": "done", "delegations": [{"role": "builder", "status": "needs_input" """)]
    [InlineData(false, """{"status": "done", "summary": "needs_input was handled" """)]
    public async Task ABlindRolesUnparsedReportAndOneThatDoesNotSayNeedsInputEndAsTheyDidAsync(bool blind, string report)
    {
        using LiveJobHarness job = new(Conversation(new FakeClaudeTurn("finished", ReportJson: report)));

        RunResult result = await LiveJobHarness.FinishedAsync(job.StartAsync(blind: blind));

        Assert.Equal(RunStatus.Success, result.Status);
        Assert.Equal(ReportStatus.Unparsed, result.ReportStatus);
        Assert.Null(result.Questions);
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains(UnparsedWarning, StringComparison.Ordinal));
    }
}
