using Claustrum.Core.Platform;
using Claustrum.Core.Process;

namespace Claustrum.Metaconcert;

// git as a diagnosis runs it. A cancel never kills it: a git stopped half way leaves lock files that stop every later command, so it is
// left to end, within its own time limit, and the cancel is honoured after it (NOTES.md "Metaconcert: the diagnosis path", "The copy").
internal static class DiagnosisGit
{
    // Inherited from a hook or a shell, any of these would point a command run in the copy at the person's checkout.
    private static readonly string[] redirecting = ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    // `folder`: the run whose record names this git while it runs, so that the next claustrum waits for one this one was killed under.
    public static async Task<(int Exit, string Output, string Error)> RunAsync(
        IPlatform platform, string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken, RunFolder? folder = null, string? index = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, string> environment = new(platform.GetEnvironmentVariables(), StringComparer.Ordinal);
        foreach (string name in redirecting)
            environment.Remove(name);
        if (index is not null)
            environment["GIT_INDEX_FILE"] = index;

        string? record = null;
        int exit;
        string output;
        string error;
        try
        {
            (exit, output, error) = await CommandProcess.RunAsync(
                "git", cwd, args, timeout, CancellationToken.None, environment,
                folder is null ? null : (pid, started) => folder.Started(new MemberProcess(record = $"git-{pid}", $"git {Verb(args)}", pid, started, Git: true)));
        }
        finally
        {
            if (record is not null)
                folder!.Ended(record);
        }

        // A terminal's signal reaches git too, and can end it before the token is cancelled: a cancel, not git saying no.
        if (SignalExit.IsCancelSignal(exit))
            await SignalExit.CancelArrivesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (exit, output, error);
    }

    public static async Task<string> MustAsync(
        IPlatform platform, string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken, RunFolder? folder = null,
        string? index = null)
    {
        (int exit, string output, string error) = await RunAsync(platform, cwd, args, timeout, cancellationToken, folder, index);
        return exit == 0 ? output : throw new MetaconcertException($"git {Verb(args)} failed in {cwd}: {error.Trim()}");
    }

    private static string Verb(string[] args) => args.FirstOrDefault(arg => !arg.StartsWith('-') && !arg.Contains('=')) ?? "";
}
