using System.ComponentModel;
using System.Diagnostics;
using Claustrum.Core.Process;

namespace Claustrum.Metaconcert;

// A claustrum that is killed leaves its members and its git commands running, in the copy the next one works in. For the process that holds
// the run's lock: whatever is recorded as running then outlived whoever started it (NOTES.md "Metaconcert: the diagnosis path").
internal static class OrphanedMembers
{
    // A start time is not exact from one read to another; the same margin as ProcessIdentity's.
    private static readonly TimeSpan skew = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan wait = TimeSpan.FromSeconds(10);

    // As long as a git that runs the repository's hooks is given.
    public static readonly TimeSpan LongestGit = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Stops the process tree of each member that is certainly ours, and waits for each git to end, which is never stopped: half way it
    /// would leave the repository locked. Refuses to go on where one may still be running.
    /// </summary>
    public static void Stop(RunFolder folder, Action<string> progress) => Stop(folder, progress, LongestGit, CancellationToken.None);

    public static void Stop(RunFolder folder, Action<string> progress, TimeSpan gitLimit, CancellationToken cancellationToken)
    {
        foreach (MemberProcess recorded in folder.Processes().OrderBy(recorded => recorded.Git))
        {
            if (recorded.Git)
                WaitFor(recorded, progress, gitLimit, cancellationToken);
            else if (ProcessIdentity.IsAlive(recorded.Pid, recorded.Started))
                Kill(recorded, progress);
            folder.Ended(recorded.Job);
        }
    }

    private static void WaitFor(MemberProcess recorded, Action<string> progress, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (!ProcessIdentity.IsAlive(recorded.Pid, recorded.Started))
            return;

        progress($"waiting for `{recorded.Member}` (process {recorded.Pid}), left running by an interrupted claustrum");
        Stopwatch waited = Stopwatch.StartNew();
        while (ProcessIdentity.IsAlive(recorded.Pid, recorded.Started))
        {
            if (waited.Elapsed >= limit)
                throw new MetaconcertException(
                    $"process {recorded.Pid} is still alive and may be the `{recorded.Member}` an interrupted claustrum left running; it is not killed. Run this again when it has ended");

            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(200));
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static void Kill(MemberProcess recorded, Action<string> progress)
    {
        string alive = $"process {recorded.Pid} is still alive and may be {recorded.Member}, left running by an interrupted claustrum";
        try
        {
            using Process process = Process.GetProcessById(recorded.Pid);
            // The pid was used again: ours is gone.
            if ((process.StartTime.ToUniversalTime() - recorded.Started).Duration() > skew)
                return;

            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(wait))
                throw new MetaconcertException($"{alive}: it did not stop. Stop it, then run this again");
            progress($"{recorded.Member}: stopped process {recorded.Pid}, left running by an interrupted claustrum");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // It ended in between.
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException or NotSupportedException)
        {
            throw new MetaconcertException($"{alive}, and it cannot be stopped from here ({ex.Message}). Stop it, then run this again");
        }
    }
}
