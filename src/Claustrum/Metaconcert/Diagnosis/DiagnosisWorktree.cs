using Claustrum.Core.Jobs;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;
using Claustrum.Roles.Sync;

namespace Claustrum.Metaconcert;

// The one copy of the repository that every member reads and changes: a linked worktree with a detached HEAD, outside the person's
// checkout and outside the run folder, which holds the held pieces. `reset` and `clean` run here, so nothing does before the folder has
// proved to be this repository's worktree and no other (NOTES.md "Metaconcert: the diagnosis path", "The copy").
internal sealed class DiagnosisWorktree(IPlatform platform, string repository, string path, string baseCommit)
{
    // A diff longer than this is cut and says so: the reader has the files themselves.
    private const int LongestDiff = 200_000;

    private static readonly TimeSpan gitTimeout = TimeSpan.FromSeconds(60);

    // `worktree add` runs the repository's checkout hook and filters, `add` its clean filters, `commit` its hooks.
    private static readonly TimeSpan repositoryCode = TimeSpan.FromMinutes(5);

    // Inherited from a hook or a shell, any of these would point a command run in the copy at the person's checkout.
    private static readonly string[] redirecting = ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    public string Path => path;

    public static string PathFor(IPlatform platform, string run, string repository) =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(JobDirectory.ResolveHome(platform), "checkouts", run, System.IO.Path.GetFileName(repository)));

    /// <summary>The checkout <paramref name="folder"/> is in: its top, the commit it is on and that commit's subject.</summary>
    public static async Task<(string Top, string Commit, string Subject)> ExamineAsync(IPlatform platform, string folder, CancellationToken cancellationToken)
    {
        (int topExit, string top, _) = await RunAsync(platform, folder, ["rev-parse", "--show-toplevel"], gitTimeout, cancellationToken);
        if (topExit != 0 || top.Trim().Length == 0)
            throw new MetaconcertException($"{folder} is not in a git checkout: a diagnosis works on a copy of a commit");

        string root = System.IO.Path.GetFullPath(top.Trim());
        (int headExit, string head, _) = await RunAsync(platform, root, ["log", "-1", "--no-show-signature", "--format=%H%n%s"], gitTimeout, cancellationToken);
        string[] lines = head.Split('\n');
        return headExit == 0 && lines.Length > 1
            ? (root, lines[0].Trim(), lines[1].Trim())
            : throw new MetaconcertException($"{root} has no commit yet: a diagnosis works on a copy of one");
    }

    /// <summary>What the person's checkout holds that no commit does. `--no-optional-locks`: looking must not rewrite its index.</summary>
    public static async Task<string[]> UncommittedAsync(IPlatform platform, string top, CancellationToken cancellationToken)
    {
        (int exit, string status, string error) = await RunAsync(
            platform, top, ["--no-optional-locks", "status", "--porcelain=v1", "-z", "--untracked-files=all", "--no-renames", "--", ".", ":(exclude).metaconcert"],
            repositoryCode, cancellationToken);
        return exit == 0
            ? [.. status.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(entry => entry.Length > 3).Select(entry => entry[3..])]
            : throw new MetaconcertException($"git status failed in {top}: {error.Trim()}");
    }

    /// <summary>Whether the folder is there and is a worktree of this repository, so that what runs in it cannot reach anything else.</summary>
    public async Task<bool> IsOursAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(System.IO.Path.Combine(path, ".git")))
            return false;

        (int prefixExit, string prefix, _) = await GitAsync(path, ["rev-parse", "--show-prefix"], cancellationToken);
        if (prefixExit != 0 || prefix.Trim().Length > 0)
            return false;

        return await CommonDirAsync(path, cancellationToken) is { } mine && await CommonDirAsync(repository, cancellationToken) == mine;
    }

    /// <summary>
    /// Makes the copy if it is not there. With <paramref name="resetTo"/> its files are that commit's, whatever a member left in it;
    /// with null they stay as they are, which is what holds a change that is on no branch.
    /// </summary>
    public async Task EnsureAsync(string? resetTo, CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken))
            await AddAsync(resetTo ?? baseCommit, cancellationToken);
        if (resetTo is null)
            return;

        await MustAsync(path, ["reset", "-q", "--hard", resetTo], repositoryCode, cancellationToken);
        await MustAsync(path, ["clean", "-q", "-f", "-d"], repositoryCode, cancellationToken);
    }

    /// <summary>What differs from the base commit, new files included, as git sees it and not as anybody says.</summary>
    public async Task<string> DiffAsync(CancellationToken cancellationToken)
    {
        await MustAsync(path, ["add", "-A"], repositoryCode, cancellationToken);
        string diff = await MustAsync(
            path, ["-c", "core.quotepath=false", "diff", "--cached", "--no-color", "--no-ext-diff", "--no-textconv", baseCommit], repositoryCode, cancellationToken);
        return diff.Length <= LongestDiff ? diff : $"{diff[..LongestDiff]}\n[cut here: the first {LongestDiff} of {diff.Length} characters of the diff; read the files]\n";
    }

    /// <summary>
    /// The change as a commit, with the repository's own identity and hooks. The failure when git refused it; a null commit and no
    /// failure when there is nothing to commit.
    /// </summary>
    public async Task<(string? Commit, string? Failure)> CommitAsync(string message, CancellationToken cancellationToken)
    {
        await MustAsync(path, ["add", "-A"], repositoryCode, cancellationToken);
        (int staged, _, _) = await GitAsync(path, ["diff", "--cached", "--quiet", "HEAD"], cancellationToken);
        if (staged != 0)
        {
            (int exit, string output, string error) = await RunAsync(platform, path, ["commit", "-q", "-m", message], repositoryCode, cancellationToken);
            if (exit != 0)
                return (null, $"{error.Trim()} {output.Trim()}".Trim());
        }

        string head = (await MustAsync(path, ["rev-parse", "HEAD"], gitTimeout, cancellationToken)).Trim();
        return (head == baseCommit ? null : head, null);
    }

    // Created from the repository and never checked out there or here, so the person can switch to it.
    public async Task BranchAsync(string branch, string commit, CancellationToken cancellationToken) =>
        await MustAsync(repository, ["branch", "-f", branch, commit], gitTimeout, cancellationToken);

    /// <summary>Removes the copy, with whatever a member left in it. No branch is touched.</summary>
    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        // `--force`: a stopped builder and a test leave files behind, and the copy is nobody's but the run's. Git also forgets a
        // worktree whose folder is gone; a repository that is gone itself refuses, and then the folder alone is left to delete.
        if (Directory.Exists(repository) && (!Directory.Exists(path) || await IsOursAsync(cancellationToken)))
            await GitAsync(repository, ["worktree", "remove", "--force", path], cancellationToken);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private async Task AddAsync(string commit, CancellationToken cancellationToken)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        if (System.IO.Path.GetDirectoryName(path) is { } parent)
            RunFolder.CreateOwnerOnly(parent);

        // `--force` for a path git still lists although its folder is gone.
        await MustAsync(repository, ["worktree", "add", "-q", "--force", "--detach", path, commit], repositoryCode, cancellationToken);
        if (!await IsOursAsync(cancellationToken))
            throw new MetaconcertException($"git made no worktree of {repository} at {path}");
    }

    private async Task<string?> CommonDirAsync(string cwd, CancellationToken cancellationToken)
    {
        (int exit, string common, _) = await GitAsync(cwd, ["rev-parse", "--git-common-dir"], cancellationToken);
        return exit == 0 && common.Trim().Length > 0 ? SyncRoot.Resolve(System.IO.Path.GetFullPath(common.Trim(), cwd)) : null;
    }

    private async Task<(int Exit, string Output, string Error)> GitAsync(string cwd, string[] args, CancellationToken cancellationToken) =>
        await RunAsync(platform, cwd, args, gitTimeout, cancellationToken);

    private async Task<string> MustAsync(string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        (int exit, string output, string error) = await RunAsync(platform, cwd, args, timeout, cancellationToken);
        return exit == 0 ? output : throw new MetaconcertException($"git {args.First(arg => !arg.StartsWith('-') && !arg.Contains('='))} failed in {cwd}: {error.Trim()}");
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(
        IPlatform platform, string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Dictionary<string, string> environment = new(platform.GetEnvironmentVariables(), StringComparer.Ordinal);
        foreach (string name in redirecting)
            environment.Remove(name);
        return await CommandProcess.RunAsync("git", cwd, args, timeout, cancellationToken, environment);
    }
}
