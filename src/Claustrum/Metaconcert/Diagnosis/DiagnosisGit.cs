using Claustrum.Core.Platform;
using Claustrum.Core.Process;

namespace Claustrum.Metaconcert;

// git as a diagnosis runs it. A cancel never kills it: a git stopped half way leaves lock files that stop every later command, so it is
// left to end, within its own time limit, and the cancel is honoured after it (NOTES.md "Metaconcert: the diagnosis path", "The copy").
internal static class DiagnosisGit
{
    // Inherited from a hook or a shell, any of these would point a command run in the copy at the person's checkout.
    private static readonly string[] redirecting = ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    public static async Task<(int Exit, string Output, string Error)> RunAsync(
        IPlatform platform, string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, string> environment = new(platform.GetEnvironmentVariables(), StringComparer.Ordinal);
        foreach (string name in redirecting)
            environment.Remove(name);
        (int exit, string output, string error) = await CommandProcess.RunAsync("git", cwd, args, timeout, CancellationToken.None, environment);

        // A terminal's signal reaches git too, and can end it before the token is cancelled: a cancel, not git saying no.
        if (SignalExit.IsCancelSignal(exit))
            await SignalExit.CancelArrivesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (exit, output, error);
    }

    public static async Task<string> MustAsync(
        IPlatform platform, string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        (int exit, string output, string error) = await RunAsync(platform, cwd, args, timeout, cancellationToken);
        return exit == 0 ? output : throw new MetaconcertException($"git {args.First(arg => !arg.StartsWith('-') && !arg.Contains('='))} failed in {cwd}: {error.Trim()}");
    }
}
