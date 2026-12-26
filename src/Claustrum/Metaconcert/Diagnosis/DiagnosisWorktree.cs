using Claustrum.Core.Jobs;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;
using Claustrum.Roles.Sync;

namespace Claustrum.Metaconcert;

// The one copy of the repository that every member reads and changes: a linked worktree with a detached HEAD, outside the person's
// checkout and outside the run folder, which holds the held pieces. `reset` and `clean` run here, so nothing does before the folder has
// proved to be this repository's worktree, and no branch of the person's is ever moved (NOTES.md "Metaconcert: the diagnosis path", "The copy").
internal sealed class DiagnosisWorktree(IPlatform platform, string repository, string path, string baseCommit)
{
    // A diff longer than this is cut and says so: the reader has the files themselves.
    private const int LongestDiff = 200_000;
    private const string KnownFile = "claustrum-known";

    private const string SetAsideMark = ".aside-";

    private static readonly TimeSpan gitTimeout = TimeSpan.FromSeconds(60);

    // `worktree add` runs the repository's checkout hook and filters, `add` its clean filters, `commit` its hooks.
    private static readonly TimeSpan repositoryCode = TimeSpan.FromMinutes(5);

    public string Path => path;

    /// <summary>The run whose record names each git run here while it runs; null where there is none yet.</summary>
    public RunFolder? Folder { get; init; }

    // Resolved: what a member may not open is written as rules on these paths, and a link on the way would walk round them.
    public static string FolderFor(IPlatform platform, string run)
    {
        return System.IO.Path.Combine(SyncRoot.Resolve(System.IO.Path.GetFullPath(JobDirectory.ResolveHome(platform))), "checkouts", run);
    }

    public static string PathFor(IPlatform platform, string run, string repository)
    {
        // A repository at the root of a drive has no name. With none the copy would be the run's folder, and its parent everybody's.
        string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(repository));
        return System.IO.Path.Combine(FolderFor(platform, run), name.Length == 0 ? "repository" : name);
    }

    /// <summary>The checkout <paramref name="folder"/> is in: its top, the commit it is on and that commit's subject.</summary>
    public static async Task<(string Top, string Commit, string Subject)> ExamineAsync(IPlatform platform, string folder, CancellationToken cancellationToken)
    {
        (int topExit, string top, _) = await DiagnosisGit.RunAsync(platform, folder, ["rev-parse", "--show-toplevel"], gitTimeout, cancellationToken);
        if (topExit != 0 || top.Trim().Length == 0)
            throw new MetaconcertException($"{folder} is not in a git checkout: a diagnosis works on a copy of a commit");

        string root = System.IO.Path.GetFullPath(top.Trim());
        (int headExit, string head, _) = await DiagnosisGit.RunAsync(platform, root, ["log", "-1", "--no-show-signature", "--format=%H%n%s"], gitTimeout, cancellationToken);
        string[] lines = head.Split('\n');
        return headExit == 0 && lines.Length > 1
            ? (root, lines[0].Trim(), lines[1].Trim())
            : throw new MetaconcertException($"{root} has no commit yet: a diagnosis works on a copy of one");
    }

    /// <summary>What the person's checkout holds that no commit does. `--no-optional-locks`: looking must not rewrite its index.</summary>
    public static async Task<string[]> UncommittedAsync(IPlatform platform, string top, CancellationToken cancellationToken)
    {
        (int exit, string status, string error) = await DiagnosisGit.RunAsync(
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

    /// <summary>Refuses to go on where git could not make the copy again: nothing of it is touched then.</summary>
    public async Task RequireRepositoryAsync(CancellationToken cancellationToken)
    {
        if (await CommonDirAsync(repository, cancellationToken) is null
            || (await GitAsync(repository, ["cat-file", "-e", $"{baseCommit}^{{commit}}"], cancellationToken)).Exit != 0)
            throw new MetaconcertException($"{repository} cannot be reached, or no longer has commit {baseCommit[..Math.Min(12, baseCommit.Length)]}");
    }

    /// <summary>Makes the copy if it is not there, and its files that commit's, whatever a member left in it, ignored files apart.</summary>
    public async Task EnsureAsync(string commit, CancellationToken cancellationToken)
    {
        // Twice -f: a repository a member made inside the copy goes too, or it would pass for somebody's work for ever.
        await ResetAsync(commit, ["-f", "-f"], cancellationToken);
        await RememberAsync(cancellationToken);
    }

    /// <summary>
    /// For members that are done and had nothing to change: HEAD is <paramref name="commit"/> and no branch, and their files stay, for
    /// the person to look at, and are not taken for anybody's work.
    /// </summary>
    public async Task LeaveAsync(string commit, CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken))
            return;

        await PointHeadAsync(commit, cancellationToken);
        try
        {
            await RememberAsync(cancellationToken);
        }
        catch (MetaconcertException)
        {
            // What cannot be recorded goes now, or it would be refused later as somebody's work (a repository with no commit).
            await EnsureAsync(commit, cancellationToken);
        }
    }

    /// <summary>Lets go of a branch a member checked out in the copy, so that the person can switch to it. No file changes.</summary>
    public async Task DetachAsync(CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken) || (await GitAsync(path, ["symbolic-ref", "-q", "HEAD"], cancellationToken)).Exit != 0)
            return;

        (int exit, string head, _) = await GitAsync(path, ["rev-parse", "-q", "--verify", "HEAD"], cancellationToken);
        await PointHeadAsync(exit == 0 ? head.Trim() : baseCommit, cancellationToken);
    }

    /// <summary>What differs from the base commit, new files included, as git sees it and not as anybody says.</summary>
    public async Task<string> DiffAsync(CancellationToken cancellationToken)
    {
        await MustAsync(path, ["add", "-A"], repositoryCode, cancellationToken);
        return await DiffOfAsync(["--cached", baseCommit], cancellationToken);
    }

    /// <summary>What <paramref name="commit"/> changes on the base commit, whatever else the files of the copy hold.</summary>
    public Task<string> DiffAsync(string commit, CancellationToken cancellationToken) => DiffOfAsync([baseCommit, commit], cancellationToken);

    /// <summary>The copy's files as one tree, new ones included and ignored ones not. Neither the files nor the copy's index change.</summary>
    public async Task<string> SnapshotAsync(CancellationToken cancellationToken)
    {
        string own = await OwnGitDirAsync(cancellationToken);
        string index = System.IO.Path.Combine(own, "index");
        string aside = System.IO.Path.Combine(own, $"snapshot-{Guid.NewGuid():N}");
        try
        {
            if (File.Exists(index))
            {
                File.Copy(index, aside);
                // git tells a file changed within the second of the index's own time by reading it: the copy must be no younger.
                File.SetLastWriteTimeUtc(aside, File.GetLastWriteTimeUtc(index));
            }

            await DiagnosisGit.MustAsync(platform, path, ["add", "-A"], repositoryCode, cancellationToken, Folder, aside);
            return (await DiagnosisGit.MustAsync(platform, path, ["write-tree"], gitTimeout, cancellationToken, Folder, aside)).Trim();
        }
        finally
        {
            File.Delete(aside);
        }
    }

    /// <summary>
    /// Makes the copy hold <paramref name="commit"/>, and the files of <paramref name="tree"/> where that is given. Whatever else it
    /// held is gone, ignored files apart: ask <see cref="AtRiskAsync"/> first.
    /// </summary>
    public async Task RestoreAsync(string commit, string? tree, CancellationToken cancellationToken)
    {
        if (tree is null)
        {
            await EnsureAsync(commit, cancellationToken);
            return;
        }

        // Once -f: a repository inside the copy may be part of the builder's change, and in no commit.
        await ResetAsync(commit, ["-f"], cancellationToken);
        await MustAsync(path, ["read-tree", "--reset", "-u", tree], repositoryCode, cancellationToken);
        // Twice now: the tree's own repositories are in the index, so what is left untracked is somebody else's.
        await MustAsync(path, ["clean", "-q", "-f", "-f", "-d"], repositoryCode, cancellationToken);
        await MustAsync(path, ["reset", "-q"], repositoryCode, cancellationToken);
    }

    /// <summary>What git ignores in the copy, a folder of such files as one name.</summary>
    public async Task<string[]> IgnoredAsync(CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken))
            return [];

        string listed = await MustAsync(
            path, ["ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory", "--no-empty-directory"], repositoryCode,
            cancellationToken);
        return listed.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// What putting the copy back would lose: files that are neither its commit's nor, where given, <paramref name="tree"/>'s, and a
    /// commit on no branch other than <paramref name="committed"/>. Nothing where there is no copy of this repository: nothing is
    /// written over then.
    /// </summary>
    public async Task<LooseWork> AtRiskAsync(string? committed, string? tree, CancellationToken cancellationToken)
    {
        return await IsOursAsync(cancellationToken) ? await LooseAsync(committed, tree, cancellationToken) : LooseWork.None;
    }

    /// <summary>
    /// The copy's files as one commit on top of the base, with the repository's own identity and hooks. The failure when git refused it;
    /// a null commit and no failure when there is nothing to commit. <c>Moved</c> says a member had left HEAD somewhere else.
    /// </summary>
    public async Task<(string? Commit, string? Failure, bool Moved)> CommitAsync(string message, CancellationToken cancellationToken)
    {
        (int attached, _, _) = await GitAsync(path, ["symbolic-ref", "-q", "HEAD"], cancellationToken);
        (_, string head, _) = await GitAsync(path, ["rev-parse", "-q", "--verify", "HEAD"], cancellationToken);
        (_, string last, _) = await GitAsync(path, ["log", "-1", "--no-show-signature", "--format=%P%n%B"], cancellationToken);
        // Made before an interruption, or by the git that claustrum left behind: it is the commit, and a second one would only fail.
        if (last.StartsWith($"{baseCommit}\n", StringComparison.Ordinal) && last.Contains(message.Trim(), StringComparison.Ordinal))
            return (head.Trim(), null, false);
        bool moved = attached == 0 || head.Trim() != baseCommit;

        // Detached at the base again, right before the commit, which so lands on no branch at all.
        await PointHeadAsync(baseCommit, cancellationToken);
        await MustAsync(path, ["add", "-A"], repositoryCode, cancellationToken);
        if ((await GitAsync(path, ["diff", "--cached", "--quiet", baseCommit], cancellationToken)).Exit == 0)
            return (null, null, moved);

        (int exit, string output, string error) = await DiagnosisGit.RunAsync(platform, path, ["commit", "-q", "-m", message], repositoryCode, cancellationToken, Folder);
        if (exit != 0)
        {
            // A hook the person's Ctrl-C stopped is no refusal.
            await SignalExit.CancelArrivesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return (null, $"{error.Trim()} {output.Trim()}".Trim(), moved);
        }

        return ((await MustAsync(path, ["rev-parse", "HEAD"], gitTimeout, cancellationToken)).Trim(), null, moved);
    }

    /// <summary>
    /// The name the run's branch can be created under: <c>metaconcert/&lt;run&gt;</c>, or another where the person's branches leave no
    /// room for it (a branch named <c>metaconcert</c> leaves none below it).
    /// </summary>
    public async Task<string> FreeBranchAsync(string run, CancellationToken cancellationToken)
    {
        string[] taken = (await MustAsync(repository, ["for-each-ref", "--format=%(refname:lstrip=2)", "refs/heads/"], gitTimeout, cancellationToken))
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return BranchNames(run).FirstOrDefault(name => !taken.Any(other => Clash(name, other)))
            ?? throw new MetaconcertException($"{repository} has branches in the way of every name this run would use ({string.Join(", ", BranchNames(run))})");
    }

    /// <summary>Puts <paramref name="commit"/> on a branch of the run's own, and returns its name. No branch that exists is ever moved.</summary>
    public async Task<(string Branch, string Commit)> BranchAsync(string run, string commit, CancellationToken cancellationToken)
    {
        // One left by an interrupted process holds the same change already.
        foreach (string name in BranchNames(run))
        {
            (int exit, string tip, _) = await GitAsync(repository, ["rev-parse", "-q", "--verify", $"refs/heads/{name}^{{commit}}"], cancellationToken);
            if (exit == 0 && await SameChangeAsync(tip.Trim(), commit, cancellationToken))
                return (name, tip.Trim());
        }

        string branch = await FreeBranchAsync(run, cancellationToken);
        await MustAsync(repository, ["branch", branch, commit], gitTimeout, cancellationToken);
        return (branch, commit);
    }

    /// <summary>Puts a commit found in the copy on a branch of its own, so that going on does not lose it.</summary>
    public async Task<string> KeepAsync(string run, string commit, CancellationToken cancellationToken)
    {
        foreach (string name in KeptNames(run))
        {
            (int exit, string at, _) = await GitAsync(repository, ["rev-parse", "-q", "--verify", $"refs/heads/{name}"], cancellationToken);
            if (exit == 0 && at.Trim() != commit)
                continue;

            if (exit != 0)
                await MustAsync(repository, ["branch", name, commit], gitTimeout, cancellationToken);
            return name;
        }

        throw new MetaconcertException($"{repository} has branches in the way of every name for a commit kept from the copy ({KeptNames(run)[0]} and on)");
    }

    /// <summary>
    /// What only the copy holds, the commit the run made (<paramref name="committed"/>) apart: that one was put on a branch, and deleting
    /// the branch is the person's business. Throws where the copy cannot be read.
    /// </summary>
    public Task<LooseWork> LooseAsync(string? committed, CancellationToken cancellationToken) => LooseAsync(committed, tree: null, cancellationToken);

    private async Task<LooseWork> LooseAsync(string? committed, string? tree, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any())
            return new LooseWork(0, null);
        if (!await IsOursAsync(cancellationToken))
            throw new MetaconcertException($"{path} cannot be read as a worktree of {repository}");

        string[] names = await UnexpectedAsync(await ChangedAsync(cancellationToken), tree, cancellationToken);

        (int exit, string read, _) = await GitAsync(path, ["rev-parse", "-q", "--verify", "HEAD"], cancellationToken);
        string head = read.Trim();
        if (exit != 0 || head == baseCommit || head == committed)
            return new LooseWork(names.Length, null, names);

        string reached = await MustAsync(
            path, ["for-each-ref", $"--contains={head}", "--format=%(refname)", "refs/heads", "refs/tags", "refs/remotes"], gitTimeout, cancellationToken);
        return new LooseWork(names.Length, reached.Trim().Length == 0 ? head : null, names);
    }

    /// <summary>
    /// Removes the lock files a killed git leaves in the copy's own git folder and on the run's branches. For the process that holds the
    /// run's lock: nothing else of this run is running git then, and nobody else owns that index.
    /// </summary>
    public async Task UnstickAsync(string run, CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken))
            return;

        string own = await OwnGitDirAsync(cancellationToken);
        foreach (string stale in Directory.EnumerateFiles(own, "*.lock"))
            File.Delete(stale);

        // What `worktree add` writes while it works, and leaves when it is killed: git would keep the entry for ever.
        string adding = System.IO.Path.Combine(own, "locked");
        if (File.Exists(adding) && File.ReadAllText(adding).Trim() == "initializing")
            File.Delete(adding);

        if (await CommonDirAsync(repository, cancellationToken) is { } common)
        {
            string[] ours = [.. BranchNames(run), .. KeptNames(run)];
            foreach (string stale in ours.Select(name => System.IO.Path.Combine(common, "refs", "heads", $"{name}.lock")).Where(File.Exists))
                File.Delete(stale);
        }
    }

    /// <summary>Earlier copies that git could not read, kept because one may hold the only copy of a change.</summary>
    public string[] SetAsideCopies()
    {
        string? parent = System.IO.Path.GetDirectoryName(path);
        return parent is not null && Directory.Exists(parent)
            ? [.. Directory.EnumerateDirectories(parent, $"{System.IO.Path.GetFileName(path)}{SetAsideMark}*").Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>Removes the copy, with whatever a member left in it. No branch is touched.</summary>
    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        // `--force` twice: a stopped member and a test leave files behind, and a git killed while adding the copy leaves it locked. Git
        // also forgets a worktree whose folder is gone; a repository that is gone itself refuses, and then the folder alone is deleted.
        if (Directory.Exists(repository) && (!Directory.Exists(path) || await IsOursAsync(cancellationToken)))
            await GitAsync(repository, ["worktree", "remove", "--force", "--force", path], cancellationToken);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static string[] BranchNames(string run) => [$"metaconcert/{run}", $"metaconcert-{run}", $"metaconcert-run-{run}"];

    // For commits found in the copy while the run goes on: the names above are the result's.
    private static string[] KeptNames(string run) => [$"metaconcert-kept-{run}", .. Enumerable.Range(2, 8).Select(n => $"metaconcert-kept-{run}-{n}")];

    // The same name, or one of them a folder of the other. Some file systems tell no case apart, so neither does this.
    private static bool Clash(string name, string other)
    {
        return name.Equals(other, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith($"{other}/", StringComparison.OrdinalIgnoreCase)
            || other.StartsWith($"{name}/", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> SameChangeAsync(string one, string other, CancellationToken cancellationToken)
    {
        (int exit, string read, _) = await GitAsync(repository, ["rev-parse", $"{one}^{{tree}}", $"{other}^{{tree}}", $"{one}^@", $"{other}^@"], cancellationToken);
        string[] lines = read.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return exit == 0 && lines.Length == 4 && lines[0] == lines[1] && lines[2] == lines[3];
    }

    // HEAD itself and not what it points to: no branch moves, and the files stay.
    private Task<string> PointHeadAsync(string commit, CancellationToken cancellationToken)
    {
        return MustAsync(path, ["update-ref", "--no-deref", "HEAD", commit], gitTimeout, cancellationToken);
    }

    private async Task AddAsync(string commit, CancellationToken cancellationToken)
    {
        // Nothing is moved before git is known to be able to make another.
        await RequireRepositoryAsync(cancellationToken);
        SetAside();
        if (System.IO.Path.GetDirectoryName(path) is { } parent)
            RunFolder.CreateOwnerOnly(parent);

        // `--force` twice for a path git still lists, and may hold locked, although its folder is gone.
        await MustAsync(repository, ["worktree", "add", "-q", "--force", "--force", "--detach", path, commit], repositoryCode, cancellationToken);
        if (!await IsOursAsync(cancellationToken))
            throw new MetaconcertException($"git made no worktree of {repository} at {path}");
    }

    // A folder that is not a worktree of the repository is moved, never deleted: it may hold the only copy of a change.
    private void SetAside()
    {
        if (!Directory.Exists(path))
            return;
        if (!Directory.EnumerateFileSystemEntries(path).Any())
        {
            Directory.Delete(path);
            return;
        }

        int number = 1;
        while (Directory.Exists($"{path}{SetAsideMark}{number}"))
            number++;
        Directory.Move(path, $"{path}{SetAsideMark}{number}");
    }

    private async Task<string?> CommonDirAsync(string cwd, CancellationToken cancellationToken)
    {
        // A process cannot be started in a folder that is not there.
        if (!Directory.Exists(cwd))
            return null;

        (int exit, string common, _) = await GitAsync(cwd, ["rev-parse", "--git-common-dir"], cancellationToken);
        return exit == 0 && common.Trim().Length > 0 ? SyncRoot.Resolve(System.IO.Path.GetFullPath(common.Trim(), cwd)) : null;
    }

    private async Task ResetAsync(string commit, string[] force, CancellationToken cancellationToken)
    {
        if (!await IsOursAsync(cancellationToken))
            await AddAsync(commit, cancellationToken);

        // Detached first: a member may have left HEAD on a branch of the person's, which `reset` would move.
        await PointHeadAsync(commit, cancellationToken);
        await MustAsync(path, ["reset", "-q", "--hard", commit], repositoryCode, cancellationToken);
        await MustAsync(path, ["clean", "-q", .. force, "-d"], repositoryCode, cancellationToken);
    }

    // What differs now is nobody's work: left by members, or shown by a fresh checkout already (line endings, a filter, names that
    // differ only in case). Kept as one tree, so that what differs from it later is somebody's.
    private async Task RememberAsync(CancellationToken cancellationToken)
    {
        string file = System.IO.Path.Combine(await OwnGitDirAsync(cancellationToken), KnownFile);
        File.Delete(file);
        if ((await ChangedAsync(cancellationToken)).Length > 0)
            File.WriteAllText(file, await SnapshotAsync(cancellationToken));
    }

    private async Task<string[]> ChangedAsync(CancellationToken cancellationToken)
    {
        string status = await MustAsync(path, ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--no-renames"], repositoryCode, cancellationToken);
        return [.. status.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(entry => entry.Length > 3).Select(entry => entry[3..])];
    }

    // The names among `changed` that do not hold what `tree` has there, or where none is given, what was remembered.
    private async Task<string[]> UnexpectedAsync(string[] changed, string? tree, CancellationToken cancellationToken)
    {
        if (changed.Length == 0)
            return changed;

        string known = System.IO.Path.Combine(await OwnGitDirAsync(cancellationToken), KnownFile);
        if ((tree ?? (File.Exists(known) ? File.ReadAllText(known) : null)) is not { } expected)
            return changed;

        try
        {
            string now = await SnapshotAsync(cancellationToken);
            string differing = await MustAsync(path, ["diff", "--name-only", "--no-renames", "-z", expected, now], gitTimeout, cancellationToken);
            HashSet<string> names = [.. differing.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
            return [.. changed.Where(name => names.Contains(name.TrimEnd('/')))];
        }
        catch (MetaconcertException)
        {
            // It cannot be told apart, so all of it counts.
            return changed;
        }
    }

    private async Task<string> OwnGitDirAsync(CancellationToken cancellationToken)
    {
        return (await MustAsync(path, ["rev-parse", "--absolute-git-dir"], gitTimeout, cancellationToken)).Trim();
    }

    private async Task<string> DiffOfAsync(string[] what, CancellationToken cancellationToken)
    {
        string diff = await MustAsync(
            path, ["-c", "core.quotepath=false", "diff", "--no-color", "--no-ext-diff", "--no-textconv", .. what], repositoryCode, cancellationToken);
        return diff.Length <= LongestDiff ? diff : $"{diff[..LongestDiff]}\n[cut here: the first {LongestDiff} of {diff.Length} characters of the diff; read the files]\n";
    }

    private Task<(int Exit, string Output, string Error)> GitAsync(string cwd, string[] args, CancellationToken cancellationToken)
    {
        return DiagnosisGit.RunAsync(platform, cwd, args, gitTimeout, cancellationToken, Folder);
    }

    private Task<string> MustAsync(string cwd, string[] args, TimeSpan timeout, CancellationToken cancellationToken)
    {
        return DiagnosisGit.MustAsync(platform, cwd, args, timeout, cancellationToken, Folder);
    }
}
