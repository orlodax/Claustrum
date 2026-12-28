using System.Text.Json;
using Claustrum.Cli;
using Claustrum.Coordination;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Cli;

// NOTES.md "A question nobody answers", in a real tree: a child asks, its architect stops to pass the question on, and the human's answer still
// reaches the child, from a shell or through the resumed architect. A `coordinate` that is cancelled keeps nothing.
public sealed class CoordinateQuestionEndToEndTests : IDisposable
{
    private const string Escalates =
        /*lang=json,strict*/ """{"status":"needs_input","summary":"a child asks","questions":[{"key":"db","prompt":"my builder asks: which database?","options":[],"allow_free_form":true}]}""";

    private const string ArchitectSession = "architect-session";

    private static readonly TimeSpan settleWithin = TimeSpan.FromSeconds(20);

    private readonly DetachedRepo fixture = new(forCoordinate: true);

    public void Dispose() => fixture.Dispose();

    private static FakeClaudeScript AsksThenDecides() => new() { Turns = [FakeClaudeTurn.Ask("which database?"), FakeClaudeTurn.Report("decided alone")] };

    private FakeClaudeScript Finishes() => new() { Turns = [FakeClaudeTurn.Report("used it")], LiveInputLog = Beside("input.log") };

    private static string Str(JsonElement? element, string name) => element?.GetProperty(name).GetString() ?? "";

    // The architect's own `run` of the child, whose exit code and output it leaves beside the scripts, then its stop on the child's question.
    private async Task<(string Coordinate, string Child)> StopTheArchitectOnItsChildsQuestionAsync()
    {
        string exitCode = Beside("exit.txt");
        string asked = Beside("asked.json");
        fixture.ScriptMembers(
            new FakeClaudeScript
            {
                Commands = [$"\"$BIN\" run builder --brief a --json > '{asked}' 2> /dev/null; echo $? > '{exitCode}'"],
                ReportJson = Escalates,
                SessionId = ArchitectSession,
            },
            AsksThenDecides());

        (CliResult process, JsonElement? result) = await fixture.Repo.CoordinateAsync();

        Assert.True(process.ExitCode == ExitCodes.NeedsInput, process.Stderr + process.Stdout);
        Assert.Equal("needs_input", Str(result, "status"));
        Assert.Equal("7", File.ReadAllText(exitCode).Trim());
        using JsonDocument early = JsonDocument.Parse(File.ReadAllText(asked));
        string child = Str(early.RootElement, "job_id");
        Assert.Contains(result?.GetProperty("warnings").EnumerateArray() ?? default, warning => warning.GetString() == TreeSettler.StoppedWarningFor(child));

        await fixture.WaitForResultAsync(child, settleWithin);
        Assert.Equal("needs_input", fixture.ResultStatus(child));
        Assert.Equal("which database?", Str(fixture.Json(child, "result.json")?.GetProperty("questions")[0], "prompt"));
        await fixture.WaitForHostGoneAsync(child);
        return (Str(result, "job_id"), child);
    }

    private string Beside(string file) => Path.Combine(Path.GetDirectoryName(fixture.Repo.ScriptPath) ?? "", file);

    private void AssertContinues(string child, string continuation)
    {
        Assert.Equal("success", fixture.ResultStatus(continuation));
        Assert.Equal(child, Str(fixture.Json(continuation, "request.json"), "parent_job_id"));
        Assert.Equal(Str(fixture.Json(child, "result.json"), "session_id"), Str(fixture.Json(continuation, "request.json"), "resume_session"));
        Assert.Contains("postgres", Assert.Single(File.ReadAllLines(Beside("input.log"))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChildsQuestionItsArchitectStoppedOnIsAnsweredWithJobsAnswerFromAShellAsync()
    {
        (_, string child) = await StopTheArchitectOnItsChildsQuestionAsync();
        fixture.ScriptMembers(new FakeClaudeScript { Fail = true }, Finishes());

        CliResult answered = await fixture.Repo.RunAsync("jobs", "answer", child, "postgres", "--json");

        Assert.True(answered.ExitCode == ExitCodes.Ok, answered.Stderr + answered.Stdout);
        using JsonDocument document = JsonDocument.Parse(answered.Stdout);
        AssertContinues(child, Str(document.RootElement, "job_id"));
    }

    [Fact]
    public async Task AResumedArchitectPassesTheAnswerOnToItsChildWithJobsAnswerAsync()
    {
        (string coordinate, string child) = await StopTheArchitectOnItsChildsQuestionAsync();
        string output = Beside("answered.json");
        fixture.ScriptMembers(
            new FakeClaudeScript { Commands = [$"\"$BIN\" jobs answer {child} postgres --json > '{output}' 2>&1"], Summary = "passed it on", SessionId = ArchitectSession },
            Finishes());

        (CliResult process, JsonElement? result) = await fixture.Repo.CoordinateResumeAsync(coordinate, "--brief", "postgres");

        Assert.True(process.ExitCode == ExitCodes.Ok, process.Stderr + process.Stdout);
        Assert.Equal("success", Str(result, "status"));
        string text = File.ReadAllText(output);
        Assert.True(text.StartsWith('{'), text);
        using JsonDocument document = JsonDocument.Parse(text);
        AssertContinues(child, Str(document.RootElement, "job_id"));
    }

    [Fact]
    public async Task ACancelledCoordinateCancelsAChildThatIsWaitingOnAQuestionAsync()
    {
        fixture.ScriptMembers(
            new FakeClaudeScript { Commands = ["\"$BIN\" run builder --brief a --detach --reply-timeout 600 > /dev/null || exit 3", "sleep 60"] },
            AsksThenDecides());
        using RunningCli coordinate = fixture.Repo.StartCli("coordinate", "--brief", "x", "--json");
        string child = await fixture.WaitForJobAsync(id => fixture.LiveState(id) == "waiting_for_input" && fixture.Host(id) is not null, "the child to ask");

        await coordinate.SendSignalAsync("TERM", DetachedRepo.Ct);
        int exit = await coordinate.WaitForExitAsync(DetachedRepo.Limit, DetachedRepo.Ct);

        Assert.True(exit == ExitCodes.Cancelled, coordinate.Stderr + coordinate.Stdout);
        using JsonDocument document = JsonDocument.Parse(coordinate.Stdout);
        Assert.Contains(document.RootElement.GetProperty("warnings").EnumerateArray(), warning => warning.GetString() == TreeSettler.WarningFor(child));
        await fixture.WaitForResultAsync(child, settleWithin);
        Assert.Equal("cancelled", fixture.ResultStatus(child));
        await fixture.WaitForHostGoneAsync(child);
    }
}
