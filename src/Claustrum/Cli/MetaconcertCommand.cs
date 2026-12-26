using System.CommandLine;
using System.Diagnostics;
using Claustrum.Core.Config;
using Claustrum.Core.Model;
using Claustrum.Delegation;
using Claustrum.Metaconcert;
using Claustrum.Roles.Sync;

namespace Claustrum.Cli;

/// <summary>`claustrum metaconcert`: Metaconcert's members run sealed, with a program and not an agent deciding what each of them sees.</summary>
internal static class MetaconcertCommand
{
    // The one backend with a sealed start (NOTES.md "A sealed start").
    private const string Backend = "claude";

    public static Command Build()
    {
        Command command = new("metaconcert", "What an idea, a plan or a text did not consider, and where its reasoning bends: found by readers that cannot see each other.")
        {
            BuildReasoning(),
        };
        foreach (Command diagnosis in DiagnosisCommands.Build())
            command.Add(diagnosis);
        return command;
    }

    private static Command BuildReasoning()
    {
        Argument<string> file = new("file") { Description = "The text to examine: an idea, a plan, a conversation, an article. Text, Markdown or PDF." };
        Option<string?> focus = new("--focus") { Description = "Examine only this part or subject of the text." };
        Option<string?> repo = new("--repo") { Description = "The folder in which claims about code are checked. Without it they are not." };
        Option<string?> language = new("--language") { Description = "Language of the findings (default: the text's own). Headings are in Italian or English." };
        Option<bool> notMine = new("--not-mine") { Description = "Somebody else wrote the text: the report says \"the author\" and not \"you\"." };
        Option<string> agentName = new("--agent-name") { Description = "What the agent of a conversation is called in the report.", DefaultValueFactory = _ => "Claude" };
        Option<string?> members = new("--members") { Description = "Use the mc-*.md files of this folder in place of the ones built in." };
        Option<bool> keep = new("--keep") { Description = "Keep everything the run wrote, the text included (default: only a receipt that quotes nobody)." };
        Option<int?> timeout = new("--timeout") { Description = "Timeout in seconds for each member." };

        Command command = new("reasoning", "Examine an idea, a plan, a conversation or any text: prints the path of a map and a report.")
        {
            file, focus, repo, language, notMine, agentName, members, keep, timeout,
        };
        command.SetAction(async parseResult =>
        {
            string? repository = parseResult.GetValue(repo) is { } folder ? Path.GetFullPath(folder) : null;
            if (repository is not null && !Directory.Exists(repository))
                throw new CliUsageException($"--repo: no such folder: {repository}");
            if (parseResult.GetValue(timeout) is <= 0)
                throw new CliUsageException("--timeout must be more than 0 seconds");

            ReasoningRequest request = new(
                SourceText.Open(AppServices.Platform, parseResult.GetRequiredValue(file)),
                NullIfBlank(parseResult.GetValue(focus)), repository, NullIfBlank(parseResult.GetValue(language)),
                parseResult.GetValue(notMine), parseResult.GetRequiredValue(agentName));
            MemberLibrary library = parseResult.GetValue(members) is { } path ? MemberLibrary.FromFolder(AppServices.Platform, path) : MemberLibrary.Embedded();
            return await RunReasoningAsync(request, library, parseResult.GetValue(keep), parseResult.GetValue(timeout));
        });
        return command;
    }

    private static async Task<int> RunReasoningAsync(ReasoningRequest request, MemberLibrary library, bool keep, int? timeoutSeconds)
    {
        // The person's own settings only: the text under examination may lie in a repository somebody else configured.
        Config config = Config.Load(AppServices.Platform, cwd: null);
        BackendConfig? backendConfig = null;
        config.Merged.Backends?.TryGetValue(Backend, out backendConfig);
        TimeSpan timeout = TimeSpan.FromSeconds(timeoutSeconds ?? config.Merged.Defaults?.TimeoutSeconds ?? DelegateEngine.DefaultTimeoutSeconds);

        RunFolder folder = RunFolder.Create(AppServices.Platform);
        using CancelSignalHandler cancel = new($"exit at once, leaving the text examined in {folder.Path}");
        long start = Stopwatch.GetTimestamp();
        try
        {
            // As typed and as the disk spells it: a rule names one path, and the text can be reached by both.
            string[] closed = [.. new[] { request.Source.Path, SyncRoot.Global(request.Source.Path).RealPath }.Distinct(StringComparer.Ordinal)];
            MemberRunner members = new(AppServices.Runner, folder, backendConfig, timeout) { ClosedFiles = closed };
            ReasoningPath path = new(library, members, folder, SafeConsole.Error);
            SafeConsole.Error($"examining {request.Source.Path}");
            ReasoningOutcome outcome = await path.RunAsync(request, cancel.Token);
            SafeConsole.Error($"finished in {Stopwatch.GetElapsedTime(start).TotalMinutes:0.0} minutes");
            return Show(request, outcome);
        }
        catch (OperationCanceledException)
        {
            return ExitCodes.Cancelled;
        }
        finally
        {
            Leave(folder, keep);
            cancel.Settled();
        }
    }

    private static int Show(ReasoningRequest request, ReasoningOutcome outcome)
    {
        if (outcome.Status != RunStatus.Success)
        {
            SafeConsole.Error($"error: {outcome.Error}");
            return RunCommand.ExitCodeFor(outcome.Status);
        }

        if (outcome.Map is not { } map)
        {
            SafeConsole.Out(MapWords.In(MapWords.LanguageOf(request.Language, request.Source.Text ?? ""), request.NotMine).Noidea);
            return ExitCodes.Ok;
        }

        // The members are paid by now: a file that cannot be written costs that file and never the report.
        DateTime now = DateTime.Now;
        string? page = Try("the map", () => MapPage.Save(AppServices.Platform, name => MapPage.Write(map, name), now));
        SafeConsole.Out(page ?? "");
        SafeConsole.Out();
        SafeConsole.Out(MapReport.Write(map));
        if (page is null)
            return ExitCodes.BackendFailure;

        Try("the row in reasoning.md", () =>
        {
            ReasoningLedger.Append(AppServices.Platform, ReasoningLedger.Row(outcome, map, request.Source.IsConversation, page, now));
            return page;
        });
        return ExitCodes.Ok;
    }

    private static string? Try(string what, Func<string> write)
    {
        try
        {
            return write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SafeConsole.Error($"warning: {what} was not written: {ex.Message}");
            return null;
        }
    }

    private static void Leave(RunFolder folder, bool keep)
    {
        if (keep)
        {
            SafeConsole.Error($"kept: {folder.Path}");
            return;
        }

        try
        {
            folder.Forget();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SafeConsole.Error($"warning: the text examined is still in {folder.Path}, which could not be emptied: {ex.Message}");
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
