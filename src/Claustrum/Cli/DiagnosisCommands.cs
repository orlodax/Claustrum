using System.CommandLine;
using Claustrum.Core.Config;
using Claustrum.Delegation;
using Claustrum.Metaconcert;

namespace Claustrum.Cli;

/// <summary>
/// `claustrum metaconcert diagnosis` and the verbs on its runs. A run stops to ask and no process stays: the text of a question goes to
/// stdout with the commands that answer it, and the exit code is <see cref="ExitCodes.NeedsInput"/>.
/// </summary>
internal static class DiagnosisCommands
{
    private const string Backend = "claude";

    private const string Unseen = "so that it does not show in the process list, which a member that runs commands can read";

    public static Command[] Build() => [BuildDiagnosis(), BuildAnswer(), BuildShow(), BuildContinue(), BuildForget()];

    private static Command BuildDiagnosis()
    {
        Argument<string> file = new("file") { Description = "The report of a bug whose cause is unknown. Text, Markdown or PDF." };
        Option<string?> repo = new("--repo") { Description = "The repository the bug is in (default: the current folder's)." };
        Option<string?> members = new("--members") { Description = "Use the mc-*.md files of this folder in place of the ones built in." };
        Option<int?> timeout = new("--timeout") { Description = "Timeout in seconds for each member." };

        Command command = new("diagnosis", "The older path: find the cause of a bug and fix it, stopping for you at the decisions. Starts a run and asks the first question.")
        {
            file, repo, members, timeout,
        };
        command.SetAction(async parseResult =>
        {
            MemberLibrary library = parseResult.GetValue(members) is { } path ? MemberLibrary.FromFolder(AppServices.Platform, path) : MemberLibrary.Embedded();
            (BackendConfig? backendConfig, int seconds) = Settings(parseResult.GetValue(timeout));
            DiagnosisRequest request = new(parseResult.GetRequiredValue(file), Path.GetFullPath(parseResult.GetValue(repo) ?? "."), seconds);
            return await RunAsync(backendConfig, run: null, (diagnosis, token) => diagnosis.StartAsync(request, library, token));
        });
        return command;
    }

    private static Command BuildAnswer()
    {
        Argument<string> run = RunArgument();
        Option<string> pause = new("--pause") { Description = "The question being answered, as its text names it (p1, p2, ...).", Required = true };
        Option<bool> go = new("--go") { Description = "Go on." };
        Option<bool> stop = new("--stop") { Description = "End the run here." };
        Option<string?> hunch = new("--hunch") { Description = "What you suspect is the cause. Kept from every member." };
        Option<string?> estimate = new("--estimate") { Description = "What you expect it to cost. Kept from every member." };
        Option<string?> test = new("--test") { Description = "The number of the hypothesis to test, or none." };
        Option<string?> sameAs = new("--same-as") { Description = "The number of the hypothesis that says the same thing as your suspicion, or none." };
        Option<bool> asWritten = new("--as-written") { Description = "What the member says it changed left the test what it was: count its result." };
        Option<bool> anotherTest = new("--another-test") { Description = "Ask for another test in place of one that could not run or did not say." };
        Option<bool> chooseAgain = new("--choose-again") { Description = "Go back to the list of hypotheses." };
        Option<bool> mapAgain = new("--map-again") { Description = "Draw the map again and write new hypotheses." };
        Option<string?> answers = new("--answers") { Description = "Your answers to the open questions." };
        Option<string?> hunchFile = FromFile("--hunch");
        Option<string?> estimateFile = FromFile("--estimate");
        Option<string?> testFile = FromFile("--test");
        Option<string?> sameAsFile = FromFile("--same-as");
        Option<string?> answersFile = FromFile("--answers");
        Option<int?> timeout = new("--timeout") { Description = "Timeout in seconds for each member from here on." };

        Command command = new("answer", "Answer the question a diagnosis waits on, and go on to the next one.")
        {
            run, pause, go, stop, hunch, hunchFile, estimate, estimateFile, test, testFile, sameAs, sameAsFile, asWritten, anotherTest, chooseAgain,
            mapAgain, answers, answersFile, timeout,
        };
        command.SetAction(async parseResult =>
        {
            string id = parseResult.GetRequiredValue(run);
            // Before anything listens for a cancel: a read of stdin blocked here listens on no token.
            if (new[] { hunchFile, estimateFile, testFile, sameAsFile, answersFile }.Count(option => parseResult.GetValue(option) == "-") > 1)
                throw new CliUsageException("only one value can come from stdin: give the others in files");
            DiagnosisAnswer answer = new(parseResult.GetRequiredValue(pause))
            {
                Go = parseResult.GetValue(go),
                Stop = parseResult.GetValue(stop),
                Hunch = Said(parseResult, hunch, hunchFile),
                Estimate = Said(parseResult, estimate, estimateFile),
                Test = Said(parseResult, test, testFile)?.Trim().ToLowerInvariant(),
                SameAs = Said(parseResult, sameAs, sameAsFile)?.Trim().ToLowerInvariant(),
                AsWritten = parseResult.GetValue(asWritten),
                AnotherTest = parseResult.GetValue(anotherTest),
                ChooseAgain = parseResult.GetValue(chooseAgain),
                MapAgain = parseResult.GetValue(mapAgain),
                Answers = Said(parseResult, answers, answersFile),
            };
            (BackendConfig? backendConfig, int seconds) = Settings(parseResult.GetValue(timeout));
            int? changed = parseResult.GetValue(timeout) is null ? null : seconds;
            return await RunAsync(backendConfig, id, (diagnosis, token) => diagnosis.AnswerAsync(id, answer, changed, token));
        });
        return command;
    }

    private static Command BuildShow()
    {
        Argument<string> run = RunArgument();
        Command command = new("show", "Print the question a diagnosis waits on again, or what it ended with.") { run };
        command.SetAction(async parseResult =>
        {
            DiagnosisPath diagnosis = new(AppServices.Platform, AppServices.Runner, backendConfig: null, SafeConsole.Error);
            string id = parseResult.GetRequiredValue(run);
            return Print(diagnosis.Show(id, await diagnosis.HeldAsync(id)));
        });
        return command;
    }

    private static Command BuildContinue()
    {
        Argument<string> run = RunArgument();
        Option<int?> timeout = new("--timeout") { Description = "Timeout in seconds for each member from here on." };
        Option<bool> discard = new("--discard-change")
        {
            Description = "Let the step drop what is uncommitted in the copy; a commit made there is put on a branch first.",
        };
        Command command = new("continue", "Go on with a diagnosis that was interrupted or could not get past a step. What finished is not run again.")
        {
            run, discard, timeout,
        };
        command.SetAction(async parseResult =>
        {
            string id = parseResult.GetRequiredValue(run);
            (BackendConfig? backendConfig, int seconds) = Settings(parseResult.GetValue(timeout));
            int? changed = parseResult.GetValue(timeout) is null ? null : seconds;
            return await RunAsync(backendConfig, id, (diagnosis, token) => diagnosis.ContinueAsync(id, changed, token), parseResult.GetValue(discard));
        });
        return command;
    }

    private static Command BuildForget()
    {
        Argument<string> run = RunArgument();
        Option<bool> discard = new("--discard-change") { Description = "Delete the copy even when files changed in it are committed nowhere." };
        Command command = new("forget", "Delete a run's folder and its copy of the repository. The branch with its change stays.") { run, discard };
        command.SetAction(async parseResult =>
        {
            DiagnosisPath diagnosis = new(AppServices.Platform, AppServices.Runner, backendConfig: null, SafeConsole.Error);
            SafeConsole.Out(await diagnosis.ForgetAsync(parseResult.GetRequiredValue(run), parseResult.GetValue(discard), CancellationToken.None));
            return ExitCodes.Ok;
        });
        return command;
    }

    private static Argument<string> RunArgument() => new("run") { Description = "The run's id, as `diagnosis` printed it." };

    // The person's own settings only: the repository under examination may be one somebody else configured.
    private static (BackendConfig?, int) Settings(int? timeout)
    {
        if (timeout is <= 0)
            throw new CliUsageException("--timeout must be more than 0 seconds");

        Config config = Config.Load(AppServices.Platform, cwd: null);
        BackendConfig? backendConfig = null;
        config.Merged.Backends?.TryGetValue(Backend, out backendConfig);
        return (backendConfig, timeout ?? config.Merged.Defaults?.TimeoutSeconds ?? DelegateEngine.DefaultTimeoutSeconds);
    }

    private static Option<string?> FromFile(string typed)
    {
        return new($"{typed}-file") { Description = $"The value of {typed} read from a file, or from stdin for '-', {Unseen}." };
    }

    // What the person says, typed or from where `--brief-file` would take it.
    private static string? Said(ParseResult parsed, Option<string?> typed, Option<string?> from)
    {
        string? value = parsed.GetValue(typed);
        if (parsed.GetValue(from) is not { } file)
            return value;
        if (value is not null)
            throw new CliUsageException($"give {typed.Name} or {from.Name}, not both");

        string read = file == "-" ? Console.In.ReadToEnd() : FileText(from.Name, file);
        return string.IsNullOrWhiteSpace(read) ? throw new CliUsageException($"{from.Name} {file}: it is empty") : read.Trim();
    }

    private static string FileText(string option, string file)
    {
        return AppServices.Platform.ReadRegularFileText(Path.GetFullPath(file), out string? refusal)
            ?? throw new CliUsageException($"{option} {file}: {refusal ?? "it cannot be read"}");
    }

    private static async Task<int> RunAsync(
        BackendConfig? backendConfig, string? run, Func<DiagnosisPath, CancellationToken, Task<DiagnosisOutcome>> move, bool discardChange = false)
    {
        DiagnosisPath diagnosis = new(AppServices.Platform, AppServices.Runner, backendConfig, SafeConsole.Error) { DiscardChange = discardChange };
        string again = run is null ? "" : $"; `claustrum metaconcert continue {run}` goes on";
        using CancelSignalHandler cancel = new($"exit at once{again}");
        try
        {
            return Print(await move(diagnosis, cancel.Token));
        }
        catch (OperationCanceledException)
        {
            SafeConsole.Error($"cancelled{again}");
            if (run is not null && await diagnosis.HeldAsync(run) is { } held)
                SafeConsole.Error(held.TrimEnd('\n'));
            return ExitCodes.Cancelled;
        }
        finally
        {
            cancel.Settled();
        }
    }

    private static int Print(DiagnosisOutcome outcome)
    {
        SafeConsole.Out(outcome.Text.TrimEnd('\n'));
        return outcome.Waiting ? ExitCodes.NeedsInput : RunCommand.ExitCodeFor(outcome.Status);
    }
}
