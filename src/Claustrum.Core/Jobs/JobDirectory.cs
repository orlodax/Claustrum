using System.Text.RegularExpressions;
using Claustrum.Core.Platform;
// Alias, not `using Claustrum.Core.Config;`: from this file's namespace (a sibling of `Config` under
// `Claustrum.Core`), the *namespace* `Claustrum.Core.Config` shadows the `Config` *type* inside it —
// an unqualified `Config.Load(...)` binds to the namespace and fails to compile.
using CoreConfig = Claustrum.Core.Config.Config;

namespace Claustrum.Core.Jobs;

// `~/.claustrum/jobs/<yyyyMMdd-HHmmss-4hex>/` (docs/PLAN.md A4); `CLAUSTRUM_HOME` relocates the
// root, e.g. for parallel worktree jobs that must not share one job tree.
public static partial class JobDirectory
{
    public static JobPaths Create(IPlatform platform)
    {
        string root = ResolveRoot(platform);
        Directory.CreateDirectory(root);
        (string id, string directory) = CreateUniqueDirectory(root);

        Prune(platform, root);

        return PathsIn(id, directory);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is exactly the shape <see cref="Create"/> mints, `yyyyMMdd-HHmmss-xxxxxxxx`. Checked before an id
    /// reaches <c>Path.Combine</c>: on Windows a drive-qualified `C:x` replaces the root, and an id typed by a user is no path.
    /// </summary>
    public static bool IsJobId(string id) => JobIdPattern().IsMatch(id);

    // ASCII classes and no IgnoreCase, so the match is ordinal whatever the culture; \z, not $, which also accepts a trailing newline.
    [GeneratedRegex(@"^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex JobIdPattern();

    /// <summary>
    /// The paths of a job directory that already exists, for the process that runs a job another one minted (a detached
    /// host, #124); null when the id is not a job id or there is no such directory.
    /// </summary>
    public static JobPaths? Open(IPlatform platform, string id)
    {
        if (!IsJobId(id))
            return null;

        string directory = Path.Combine(ResolveRoot(platform), id);
        return Directory.Exists(directory) ? PathsIn(id, directory) : null;
    }

    /// <summary>The paths of a job whose folder the caller made and owns, outside the store: nothing here creates, claims or prunes it.</summary>
    public static JobPaths PathsIn(string id, string directory) => new(
        id,
        directory,
        Path.Combine(directory, "request.json"),
        Path.Combine(directory, "system.md"),
        Path.Combine(directory, "stdout.log"),
        Path.Combine(directory, "stderr.log"),
        Path.Combine(directory, "result.json"));

    // The id must be unique across *processes*, not just within one: M3 fans builders out as N
    // concurrent `claustrum run` processes that all start inside the same wall-clock second, and the
    // id names the job directory, the `claustrum/<id>` branch and the `.claustrum/worktrees/<id>`
    // path. The old 16-bit suffix collided at ~1-in-65536 per same-second pair, and
    // Directory.CreateDirectory is idempotent, so a collision silently gave two jobs one directory to
    // clobber each other's result.json in (review finding). 32 bits plus an atomic CreateNew claim on
    // a marker file inside the candidate directory makes it a retry instead of a corruption.
    private static (string Id, string Directory) CreateUniqueDirectory(string root)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            string id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Random.Shared.Next():x8}";
            string directory = Path.Combine(root, id);
            Directory.CreateDirectory(directory);
            try
            {
                // CreateNew is the only filesystem primitive here that is atomic across processes:
                // whoever creates .claim owns the directory, everyone else retries with a new id.
                using (new FileStream(Path.Combine(directory, ".claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }

                return (id, directory);
            }
            catch (IOException)
            {
                // Another process already claimed this id; leave its directory alone and re-roll.
            }
        }

        throw new IOException($"could not allocate a unique job id under '{root}' after 16 attempts");
    }

    // jobs.keep_last (docs/PLAN.md A7, review finding #5). The job store is one global
    // `~/.claustrum/jobs` tree regardless of which repo a run happens in (ResolveRoot below never
    // takes a cwd), so pruning deliberately reads only the non-repo config layers (builtin/user/env)
    // — a repo's own claustrum.json can't scope a policy over another repo's job history anyway.
    private static void Prune(IPlatform platform, string root)
    {
        int keepLast = CoreConfig.Load(platform, platform.HomeDirectory).Merged.Jobs?.KeepLast ?? 200;
        IEnumerable<string> stale = Directory.EnumerateDirectories(root)
            .OrderDescending(StringComparer.Ordinal)
            .Skip(keepLast);

        foreach (string directory in stale)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort: a directory still open (e.g. a log handle) is left for the next prune.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // Public so `claustrum jobs list|show|logs` (CLI, builder slice 2026-09-13) can find existing job
    // directories without creating a new one.
    public static string ResolveRoot(IPlatform platform) => Path.Combine(ResolveHome(platform), "jobs");

    // The job's receipt exists: the signal `jobs list`/`show` trust, and since R3 the only one on which
    // `run --branch` frees the job's worktree.
    public static bool HasResult(string jobsRoot, string jobId) => File.Exists(Path.Combine(jobsRoot, jobId, "result.json"));

    // `jobs clean`'s "done with", the human's explicit sweep. A job directory gone entirely counts too:
    // hard-killed before writing one, or pruned by jobs.keep_last — otherwise its worktree waits for a
    // signal that can never appear. ⚠ Only while the jobs root itself exists: pointed at a different
    // CLAUSTRUM_HOME (or a fresh machine) every job looks "missing", and live worktrees would be taken
    // for finished ones. Even so a job of another home looks gone here, so `run --branch` keeps to
    // HasResult (R3).
    public static bool IsFinished(string jobsRoot, string jobId) =>
        HasResult(jobsRoot, jobId) || (Directory.Exists(jobsRoot) && !Directory.Exists(Path.Combine(jobsRoot, jobId)));

    // `$CLAUSTRUM_HOME` or `~/.claustrum`: the one root every on-disk store hangs off — `jobs/` above
    // and BudgetLedger's `budget/` — so a test (or a parallel worktree) that relocates the home
    // isolates all of them together instead of one and not the other.
    public static string ResolveHome(IPlatform platform) =>
        platform.GetEnvironmentVariable("CLAUSTRUM_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(platform.HomeDirectory, ".claustrum");
}
