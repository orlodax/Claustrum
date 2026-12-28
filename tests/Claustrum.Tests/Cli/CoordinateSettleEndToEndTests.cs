using System.Text.Json;
using Claustrum.Cli;
using Claustrum.Coordination;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Cli;

// #124 stage 2 review F1, the settle end: one real `coordinate` through the built binary, whose fake architect starts detached children of
// its tree. DetachedRepo kills any host a failure leaves.
public sealed class CoordinateSettleEndToEndTests : IDisposable
{
    private static readonly TimeSpan cancelWithin = TimeSpan.FromSeconds(20);

    private readonly DetachedRepo fixture = new(forCoordinate: true);

    public void Dispose() => fixture.Dispose();

    // One real `coordinate`, whose fake architect starts two detached children of its tree and cancels the first itself, then ends. The
    // second is still waiting, so coordinate's settle stops it on its question (answerable, not cancelled) and lists it, and only it, in the receipt it returns and the one on disk.
    [Fact]
    public async Task CoordinateSettleStopsAWaitingChildOnItsQuestionAndListsItInBothReceiptsAsync()
    {
        string ids = Path.Combine(Path.GetDirectoryName(fixture.Repo.ScriptPath) ?? "", "ids.txt");
        fixture.ScriptMembers(
            new FakeClaudeScript
            {
                Commands =
                [
                    "A=$(\"$BIN\" run builder --brief a --detach --reply-timeout 600) || exit 3",
                    "B=$(\"$BIN\" run builder --brief b --detach --reply-timeout 600) || exit 3",
                    $"printf '%s\\n' \"$A\" \"$B\" > '{ids}'",
                    "\"$BIN\" jobs cancel \"$A\" > /dev/null 2>&1",
                ],
                Summary = "started two children",
            },
            new FakeClaudeScript { Turns = [FakeClaudeTurn.Ask("hold on")] });
        using CancellationTokenSource stop = new();
        Task<string[]> watcher = fixture.WatchForTornFilesAsync(stop.Token, "owner.json", "host.json", "host-request.json");

        (CliResult process, JsonElement? parsed) = await fixture.Repo.CoordinateAsync();
        await stop.CancelAsync();

        Assert.True(process.ExitCode == ExitCodes.Ok, process.Stderr + process.Stdout);
        JsonElement result = parsed ?? throw new InvalidOperationException(process.Stdout);
        string[] childIds = File.ReadAllLines(ids);
        string cancelledByArchitect = childIds[0];
        string remaining = childIds[1];
        string coordinate = result.GetProperty("job_id").GetString() ?? "";
        string expected = TreeSettler.StoppedWarningFor(remaining);

        string[] returned = [.. result.GetProperty("warnings").EnumerateArray().Select(warning => warning.GetString() ?? "")];
        string[] onDisk = [.. fixture.Json(coordinate, "result.json")?.GetProperty("warnings").EnumerateArray().Select(warning => warning.GetString() ?? "") ?? []];
        Assert.Contains(expected, returned);
        Assert.Contains(expected, onDisk);
        Assert.DoesNotContain(returned, warning => warning.Contains(cancelledByArchitect, StringComparison.Ordinal));
        Assert.DoesNotContain(onDisk, warning => warning.Contains(cancelledByArchitect, StringComparison.Ordinal));

        // `jobs show` reads the disk, and shows the same warning.
        CliResult show = await fixture.Repo.RunAsync("jobs", "show", coordinate);
        Assert.Contains(expected, show.Stdout, StringComparison.Ordinal);

        await fixture.WaitForResultAsync(remaining, cancelWithin);
        Assert.Equal("needs_input", fixture.ResultStatus(remaining));
        Assert.Equal("hold on", fixture.Json(remaining, "result.json")?.GetProperty("questions")[0].GetProperty("prompt").GetString());
        Assert.Equal("cancelled", fixture.ResultStatus(cancelledByArchitect));
        await fixture.WaitForHostGoneAsync(remaining);
        Assert.True(fixture.Host(remaining)?.Tree == coordinate, "the host recorded the coordinate job as its tree");
        Assert.True(File.Exists(Path.Combine(fixture.JobDir(coordinate), "owner.json")));
        Assert.Empty(await watcher);
        Assert.Empty(Directory.GetFiles(fixture.JobDir(coordinate), "*.tmp"));
    }
}
