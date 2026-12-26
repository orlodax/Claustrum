using System.ComponentModel;
using System.Diagnostics;
using Claustrum.Core.Process;

namespace Claustrum.Metaconcert;

// A claustrum that is killed leaves its members running, and a builder left so goes on writing into the copy the next one works in. For the
// process that holds the run's lock: whatever is recorded as running then outlived whoever started it (NOTES.md "Metaconcert: the diagnosis path").
internal static class OrphanedMembers
{
    // A start time is not exact from one read to another; the same margin as ProcessIdentity's.
    private static readonly TimeSpan skew = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan wait = TimeSpan.FromSeconds(10);

    /// <summary>Stops the process tree of each that is certainly ours; refuses to go on where one may be and cannot be stopped.</summary>
    public static void Stop(RunFolder folder, Action<string> progress)
    {
        foreach (MemberProcess recorded in folder.Processes())
        {
            if (ProcessIdentity.IsAlive(recorded.Pid, recorded.Started))
                Kill(recorded, progress);
            folder.Ended(recorded.Job);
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
