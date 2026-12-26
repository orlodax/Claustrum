using System.Globalization;
using Claustrum.Core.Backends;
using Claustrum.Core.Jobs;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;

namespace Claustrum.Core.Tests.Process;

// A caller that may be killed before its child needs the pid and start time of every process it starts, to find them again.
public sealed class ProcessRunnerStartedTests : IDisposable
{
    private readonly DirectoryInfo announced = Directory.CreateTempSubdirectory("claustrum-announced-");

    public void Dispose() => announced.Delete(recursive: true);

    [Fact]
    public async Task TheCallerIsToldThePidAndStartTimeOfTheChildAsync()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("the child prints its own pid with a POSIX shell.");

        List<(int Pid, DateTimeOffset Started)> told = [];
        DateTimeOffset before = DateTimeOffset.UtcNow;

        ProcessOutcome outcome = await RunAsync(Echo(), (pid, started) => told.Add((pid, started)), live: null);

        (int pid, DateTimeOffset started) = Assert.Single(told);
        Assert.Equal(outcome.Stdout.Trim(), pid.ToString(CultureInfo.InvariantCulture));
        // The margin ProcessIdentity reads a start time with.
        Assert.InRange(started, before.AddSeconds(-5), DateTimeOffset.UtcNow.AddSeconds(5));
    }

    // A run that resumes per turn starts a process a turn: each one is a process somebody may have to stop.
    [Fact]
    public async Task EveryTurnsProcessIsToldAsync()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("the child prints its own pid with a POSIX shell.");

        List<int> told = [];

        ProcessOutcome outcome = await RunAsync(Echo(), (pid, _) => told.Add(pid), new OneMoreTurn(Echo()));

        Assert.Equal(2, told.Count);
        Assert.Equal(outcome.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries), told.Select(pid => pid.ToString(CultureInfo.InvariantCulture)));
    }

    // Prints its pid and lives until it was announced: a child that is already gone has no start time to tell, and macOS forgets it at once
    // (CI 2026-12-26, where a bare `echo $$` lost that race).
    private ProcessSpec Echo() => new("sh", ["-c", "echo $$; until [ -e \"$0/$$\" ]; do sleep 0.01; done", announced.FullName], Path.GetTempPath(), [], []);

    private async Task<ProcessOutcome> RunAsync(ProcessSpec spec, Action<int, DateTimeOffset> onStarted, IProcessLive? live)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("claustrum-started-");
        try
        {
            JobPaths job = JobDirectory.PathsIn("job", directory.FullName);
            return await new ProcessRunner(new RealPlatform()).RunAsync(
                spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken, live, Announced);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        void Announced(int pid, DateTimeOffset started)
        {
            onStarted(pid, started);
            File.WriteAllText(Path.Combine(announced.FullName, pid.ToString(CultureInfo.InvariantCulture)), "");
        }
    }

    private sealed class OneMoreTurn(ProcessSpec next) : IProcessLive
    {
        private ProcessSpec? waiting = next;

        public bool ReportDelivered => false;

        public bool PerTurn => true;

        public void Attach(PausableDeadline deadline)
        {
        }

        public void OnStdoutLine(string line)
        {
        }

        public Task RunAsync(TextWriter? stdin, CancellationToken processEnded) => Task.CompletedTask;

        public void TurnEnded(int exitCode, string stdout, string stderr)
        {
        }

        public Task<ProcessSpec?> NextTurnAsync(CancellationToken cancellationToken)
        {
            ProcessSpec? turn = waiting;
            waiting = null;
            return Task.FromResult(turn);
        }

        public void NextTurnFailed(string reason)
        {
        }

        public void Ended()
        {
        }
    }
}
