using Claustrum.Cli;
using Claustrum.Core.Model;
using Claustrum.Delegation;

namespace Claustrum.Tests.Delegation;

// The brief `jobs answer` resumes a role with. A question left out is still the human's: the brief says it is open and never hands it to the role.
public sealed class JobAnsweringComposeTests
{
    private const string DoNotAskAgain = "do not ask them again";

    private static readonly RunResult asked = new(
        SchemaVersion: "1", JobId: "20261228-120000-0badcafe", Status: RunStatus.NeedsInput, Backend: "claude", Model: "a-model", Role: "builder",
        FinalMessage: "", ChangedFiles: [], Diff: null, DiffTruncated: false, SessionId: "s", CostUsd: null, Usage: null, ExitCode: 0, LogPath: "",
        DurationSeconds: 1, Error: null, Raw: null, Report: null, ReportStatus: ReportStatus.Ok, Warnings: [],
        Questions:
        [
            new ReportQuestion("db", "Which database?", ["sqlite", "postgres"], AllowFreeForm: false),
            new ReportQuestion("name", "What to call it?", [], AllowFreeForm: true),
        ]);

    [Fact]
    public void AQuestionLeftOutIsHandedBackAsStillOpenAndNeverAsTheRolesToDecide()
    {
        string brief = JobAnswering.Compose(asked, new Dictionary<string, string> { ["db"] = "sqlite" }, text: null);

        Assert.Contains("answered some of the questions you stopped on; the others are still open and still theirs", brief, StringComparison.Ordinal);
        Assert.Contains("- db: Which database?\n  Answer: sqlite\n", brief, StringComparison.Ordinal);
        Assert.Contains("- name: What to call it?\n  Answer: (not answered yet: do not decide it;", brief, StringComparison.Ordinal);
        Assert.Contains("stop with needs_input and ask it again", brief, StringComparison.Ordinal);
        Assert.DoesNotContain(DoNotAskAgain, brief, StringComparison.Ordinal);
        Assert.DoesNotContain("decide it yourself", brief, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("open_decisions", brief, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankAnswerIsRefusedInsteadOfCountingAsAnAnswer(string blank)
    {
        CliUsageException refused = Assert.Throws<CliUsageException>(() =>
            JobAnswering.Compose(asked, new Dictionary<string, string> { ["db"] = "sqlite", ["name"] = blank }, text: null));

        Assert.Contains("'name' is empty", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithEveryQuestionAnsweredTheBriefSaysNotToAskAgainAndLeavesNoneOpen()
    {
        string brief = JobAnswering.Compose(asked, new Dictionary<string, string> { ["db"] = "sqlite", ["name"] = "widgets" }, text: null);

        Assert.Equal(
            "The human has answered the questions you stopped on. Continue from where you stopped; do not ask them again.\n"
            + "\n- db: Which database?\n  Answer: sqlite\n\n- name: What to call it?\n  Answer: widgets\n\nFinish with your claustrum-report as before.",
            brief);
    }

    [Fact]
    public void AFreeTextReplyAnswersThemAll()
    {
        string brief = JobAnswering.Compose(asked, answers: null, "sqlite, and call it widgets");

        Assert.Contains(DoNotAskAgain, brief, StringComparison.Ordinal);
        Assert.Contains("Their answer:\n\nsqlite, and call it widgets\n", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("not answered", brief, StringComparison.Ordinal);
    }
}
