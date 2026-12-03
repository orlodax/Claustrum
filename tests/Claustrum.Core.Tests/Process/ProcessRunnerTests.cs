using Claustrum.Core.Backends;
using Claustrum.Core.Jobs;
using Claustrum.Core.Platform;
using Claustrum.Core.Process;

namespace Claustrum.Core.Tests.Process;

// Spawns a real trivial process (docs brief item 3's fifth bullet) to prove EnvAllowList is
// actually wired into the child's environment, not just unit-tested in isolation — NOTES.md "Env
// allow-list is dead without clearing ProcessStartInfo.Environment" was exactly this kind of bug.
public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task FilteredEnvVarNeverReachesTheChildButInjectedEnvDoesAsync()
    {
        string marker = "CLAUSTRUM_TEST_SECRET_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(marker, "leak-me-not");
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = DumpEnvCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), new Dictionary<string, string> { ["CLAUSTRUM_TEST_INJECTED"] = "hello" }, []);
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(0, outcome.ExitCode);
            Assert.DoesNotContain(marker, outcome.Stdout, StringComparison.Ordinal);
            Assert.Contains("CLAUSTRUM_TEST_INJECTED", outcome.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(marker, null);
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    [Fact]
    public async Task PassthroughAllLetsTheFilteredVarReachTheChildAsync()
    {
        string marker = "CLAUSTRUM_TEST_SECRET_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(marker, "now-visible");
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = DumpEnvCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], []);
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: true, onStreamLine: null, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Contains(marker, outcome.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(marker, null);
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // #159: ProcessSpec.RemoveEnv is dropped last, from whatever the allow-list, `env_passthrough: all` or the spec's own env supplied.
    [Fact]
    public async Task ARemovedNameNeverReachesTheChildWhateverSuppliedItAsync()
    {
        string fromHost = "CLAUSTRUM_TEST_HOST_" + Guid.NewGuid().ToString("N");
        string fromSpec = "CLAUSTRUM_TEST_SPEC_" + Guid.NewGuid().ToString("N");
        EnvPlatform platform = new(ClaustrumOs.Linux, new Dictionary<string, string>
        {
            ["ANTHROPIC_AUTH_TOKEN"] = "host-token-" + fromHost, // allow-listed by the ANTHROPIC_ prefix
            [fromHost] = "host-value-" + fromHost,               // only passthrough-all lets this one in
            ["ANTHROPIC_OTHER"] = "kept-by-allow-list",
        });

        foreach (bool passthroughAll in new[] { false, true })
        {
            string stdout = await DumpAsync(platform, new Dictionary<string, string> { [fromSpec] = "spec-value-" + fromSpec }, [fromHost, "ANTHROPIC_AUTH_TOKEN", fromSpec], passthroughAll);

            Assert.DoesNotContain("host-token-", stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("host-value-", stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("spec-value-", stdout, StringComparison.Ordinal);
            Assert.Contains("ANTHROPIC_OTHER=kept-by-allow-list", stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ANameNobodyRemovesStillReachesTheChildAlongsideTheRemovedOneAsync()
    {
        EnvPlatform platform = new(ClaustrumOs.Linux, new Dictionary<string, string> { ["ANTHROPIC_AUTH_TOKEN"] = "host-token" });

        string stdout = await DumpAsync(platform, new Dictionary<string, string> { ["CLAUSTRUM_TEST_INJECTED"] = "hello" }, ["ANTHROPIC_BASE_URL"], passthroughAll: false);

        Assert.Contains("ANTHROPIC_AUTH_TOKEN=host-token", stdout, StringComparison.Ordinal);
        Assert.Contains("CLAUSTRUM_TEST_INJECTED=hello", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnUnixARemovedNameMatchesExactlyAndADifferentlyCasedOneSurvivesAsync()
    {
        // A real Windows child cannot hold two names that differ only in case, so the twin cannot survive there (CI, 2026-12-03).
        if (OperatingSystem.IsWindows())
            Assert.Skip("a Windows process environment folds names that differ only in case.");

        string stdout = await DumpAsync(new EnvPlatform(ClaustrumOs.Linux, []), new Dictionary<string, string> { ["anthropic_auth_token"] = "lower-case-survives", ["ANTHROPIC_AUTH_TOKEN"] = "upper-case-goes" }, ["ANTHROPIC_AUTH_TOKEN"], passthroughAll: false);

        Assert.Contains("anthropic_auth_token=lower-case-survives", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("upper-case-goes", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnWindowsARemovedNameMatchesWhateverItsCaseAsync()
    {
        string stdout = await DumpAsync(new EnvPlatform(ClaustrumOs.Windows, []), new Dictionary<string, string> { ["anthropic_auth_token"] = "lower-case-goes", ["Anthropic_Base_Url"] = "mixed-case-goes", ["KEEP_ME"] = "kept" }, ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"], passthroughAll: false);

        Assert.DoesNotContain("lower-case-goes", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("mixed-case-goes", stdout, StringComparison.Ordinal);
        Assert.Contains("KEEP_ME=kept", stdout, StringComparison.Ordinal);
    }

    private static async Task<string> DumpAsync(IPlatform platform, Dictionary<string, string> specEnv, string[] removeEnv, bool passthroughAll)
    {
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = DumpEnvCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), specEnv, [], RemoveEnv: removeEnv);

            ProcessOutcome outcome = await new ProcessRunner(platform).RunAsync(spec, backendConfig: null, job, passthroughAll, onStreamLine: null, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(0, outcome.ExitCode);
            return outcome.Stdout;
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // The real platform's PATH (so `sh`/`cmd` resolve and run) with another OS's name rules and a chosen host environment added.
    private sealed class EnvPlatform(ClaustrumOs os, Dictionary<string, string> hostEnv) : IPlatform
    {
        private readonly RealPlatform real = new();

        public ClaustrumOs Os => os;
        public string HomeDirectory => real.HomeDirectory;
        public string? GetEnvironmentVariable(string name) => GetEnvironmentVariables().GetValueOrDefault(name);
        public IReadOnlyDictionary<string, string> GetEnvironmentVariables()
        {
            Dictionary<string, string> env = new(StringComparer.Ordinal);
            foreach ((string name, string value) in real.GetEnvironmentVariables())
            {
                if (name.ToUpperInvariant() is "PATH" or "SYSTEMROOT" or "COMSPEC" or "PATHEXT")
                    env[name] = value;
            }

            foreach ((string name, string value) in hostEnv)
                env[name] = value;

            return env;
        }

        public string[] GetPathEntries() => real.GetPathEntries();
        public string[] GetPathExtensions() => real.GetPathExtensions();
        public bool FileExists(string path) => real.FileExists(path);
        public bool PathExists(string path) => real.PathExists(path);
        public string ReadAllText(string path) => real.ReadAllText(path);
        public string? ReadRegularFileText(string path, out string? refusal) => real.ReadRegularFileText(path, out refusal);
    }

    // Finding #11's fix is two lines that have to stay together: RedirectStandardInput = true *and*
    // StandardInput.Close(). Redirecting without closing leaves the child on a pipe nobody ever
    // writes to, so a child that reads stdin blocks until the run's own timeout — which is what this
    // catches, on either OS. (Dropping both lines instead is only observable against a real host
    // with a live stdin pipe: see Claustrum.Tests' McpStdioServerTests, and note the measurement
    // there that the resulting hang reproduces on Windows but not on Linux.)
    [Fact]
    public async Task AChildThatReadsStdinSeesEofInsteadOfBlockingAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = ReadStdinCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], []);
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Equal(ProcessTermination.Completed, outcome.Termination);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // ProcessSpec.StdinText (issue #14, NOTES.md "The cursor backend, validated against a real
    // install"): cursor-agent -p reads its whole prompt from stdin when argv carries none.
    [Fact]
    public async Task StdinTextIsWrittenAndTheChildSeesEofAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = ReadStdinCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], [], StdinText: "the rendered prompt");
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Equal(ProcessTermination.Completed, outcome.Termination);
            Assert.Contains("the rendered prompt", outcome.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // NOTES.md: "a prompt past the pipe buffer would otherwise deadlock against a child blocked on
    // an undrained stdout" — this child never reads stdin at all, so the write itself has to be the
    // thing the run's timeout cancels, not WaitForExitAsync.
    [Fact]
    public async Task APromptLargerThanThePipeBufferEndsAtTheTimeoutInsteadOfHangingAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = SleepCommand(30);
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], [], StdinText: new string('x', 256 * 1024));
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(3), CancellationToken.None);

            Assert.Equal(ProcessTermination.TimedOut, outcome.Termination);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    [Fact]
    public async Task AUtf8PromptArrivesByteExactWithNoBomAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            const string prompt = "héllo — ⚙ tëst";
            (string exe, string[] args) = ReadStdinCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], [], StdinText: prompt);
            ProcessRunner runner = new(new RealPlatform());

            ProcessOutcome outcome = await runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Equal(ProcessTermination.Completed, outcome.Termination);
            Assert.Contains(prompt, outcome.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain('﻿', outcome.Stdout);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // #123 review fix: the stream callback runs on a thread-pool thread inside OutputDataReceived, where an exception ends the whole
    // process. A callback that chokes costs its line, never the run - the first failure is said once on stderr, the rest dropped.
    [Fact]
    public async Task AStreamCallbackThatThrowsCostsOnlyItsLineNotTheRunAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            (string exe, string[] args) = PrintLinesCommand(job.Directory, "one", "two", "three");
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], []);
            int calls = 0;

            ProcessOutcome outcome = await new ProcessRunner(new RealPlatform()).RunAsync(
                spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: _ => { Interlocked.Increment(ref calls); throw new InvalidOperationException("formatter choked"); },
                TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(0, outcome.ExitCode);
            Assert.Equal(ProcessTermination.Completed, outcome.Termination);
            Assert.Equal(["one", "two", "three"], outcome.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Assert.Equal(3, calls);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // F15: a stream line that is JSON but no event object, or an event with fields of the wrong type, goes through the real
    // callback path (formatter inside ProcessRunner's guard) without ending the run or losing a line of the log.
    [Fact]
    public async Task NonObjectJsonAndWrongTypedFieldsGoThroughTheFormatterCallbackWithoutEndingTheRunAsync()
    {
        JobPaths job = CreateTempJob();
        try
        {
            string[] lines = ["[1,2,3]", "\"just a string\"", "42", "null", /*lang=json,strict*/ "{\"type\":5}", /*lang=json,strict*/ "{\"type\":\"assistant\",\"message\":[]}", /*lang=json,strict*/ "{\"type\":\"text\",\"part\":{\"text\":5}}", "plain text"];
            (string exe, string[] args) = PrintLinesCommand(job.Directory, lines);
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], []);
            Core.Backends.Claude.ClaudeStreamFormatter claude = new("");
            Core.Backends.Opencode.OpencodeStreamFormatter opencode = new("");
            System.Collections.Concurrent.ConcurrentQueue<string> echoed = [];

            ProcessOutcome outcome = await new ProcessRunner(new RealPlatform()).RunAsync(
                spec, backendConfig: null, job, envPassthroughAll: false,
                onStreamLine: line =>
                {
                    // Not the guard's catch: each formatter must itself return, or this test's own count would fall short.
                    if (claude.FormatLine(line) is { } fromClaude)
                        echoed.Enqueue(fromClaude);
                    if (opencode.FormatLine(line) is { } fromOpencode)
                        echoed.Enqueue(fromOpencode);
                },
                TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(0, outcome.ExitCode);
            Assert.Equal(lines, outcome.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Assert.Equal(lines, File.ReadAllLines(job.StdoutLog).Select(line => line.Trim()));
            Assert.NotEmpty(echoed);
        }
        finally
        {
            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // ProcessRunner.stdoutLog is opened with AutoFlush = true (NOTES.md/the field's own comment)
    // specifically so JobManager.GetStatus's "last output line" has something to report while a job is
    // still running — this proves the log file actually grows mid-run rather than only appearing whole
    // at exit. Polls for the first line with a bounded wait instead of a fixed sleep, so the assertion
    // is deterministic without being slow on a fast machine or flaky on a loaded one.
    [Fact]
    public async Task StdoutLogGrowsWhileTheProcessIsStillRunningAsync()
    {
        JobPaths job = CreateTempJob();
        using CancellationTokenSource cts = new();
        Task<ProcessOutcome>? run = null;
        try
        {
            (string exe, string[] args) = GrowingOutputCommand();
            ProcessSpec spec = new(exe, args, Path.GetTempPath(), [], []);
            ProcessRunner runner = new(new RealPlatform());

            run = runner.RunAsync(spec, backendConfig: null, job, envPassthroughAll: false, onStreamLine: null, TimeSpan.FromSeconds(30), cts.Token);

            string firstLine = await PollForFirstLineAsync(job.StdoutLog, TimeSpan.FromSeconds(10));
            Assert.Equal("a", firstLine);
            // The process is still asleep (it prints "b" only after a 5 s sleep): the log has grown to
            // exactly its first line, proof this was read mid-run and not after the process exited.
            Assert.False(run.IsCompleted, "the process finished before the mid-run read — the test proves nothing");

            ProcessOutcome outcome = await run;
            Assert.Equal(0, outcome.ExitCode);
            Assert.Contains("b", await File.ReadAllTextAsync(job.StdoutLog, TestContext.Current.CancellationToken));
        }
        finally
        {
            // Cancel and await the run before deleting: an assertion thrown mid-run left the child
            // still holding stderr.log open, and Directory.Delete on Windows fails on that open
            // handle instead of surfacing the assertion (windows-latest, PR #26).
            cts.Cancel();
            if (run is not null)
            {
                try
                {
                    await run;
                }
                catch
                {
                    // Already asserted on the success path above; here we only need the child gone.
                }
            }

            Directory.Delete(job.Directory, recursive: true);
        }
    }

    // Reads through JobLog, the same FileShare.ReadWrite path production takes to read a live log
    // (NOTES.md "Reading a live job log needs FileShare.ReadWrite") — File.ReadAllLinesAsync's
    // default FileShare.Read cannot open a file ProcessRunner's StreamWriter still holds for
    // writing, which is exactly the windows-latest IOException this test used to hit (PR #26).
    private static async Task<string> PollForFirstLineAsync(string logPath, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            string? firstLine = File.Exists(logPath) ? JobLog.ReadLines(logPath).FirstOrDefault() : null;
            if (firstLine is not null)
                return firstLine;

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"'{logPath}' never gained a first line within {timeout}");
    }

    // No spaces around `&`: cmd.exe echoes the text verbatim up to `&`, so "echo a & …" prints
    // "a " (trailing space) and fails Assert.Equal("a", firstLine). `timeout /t 1` also doesn't work
    // here — it refuses "Input redirection is not supported" when stdin is redirected, which
    // ProcessRunner always does; `ping -n 2 127.0.0.1 >nul` is the one-second sleep that survives it.
    // The lines go through a file the child prints, not through the command line: quotes and brackets need no shell escaping on either OS.
    private static (string Exe, string[] Args) PrintLinesCommand(string directory, params string[] lines)
    {
        string file = Path.Combine(directory, "lines.txt");
        File.WriteAllLines(file, lines);
        return OperatingSystem.IsWindows() ? ("cmd", ["/c", "type", file]) : ("cat", [file]);
    }

    // Five seconds between the lines, not one: a loaded windows-latest runner finished the old 1 s gap before the
    // mid-run read (CI, 2026-10-15), and the test then proves nothing.
    private static (string Exe, string[] Args) GrowingOutputCommand() => OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "echo a&ping -n 6 127.0.0.1 >nul&echo b"])
        : ("sh", ["-c", "echo a; sleep 5; echo b"]);

    private static (string Exe, string[] Args) SleepCommand(int seconds) => OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "ping", "-n", (seconds + 1).ToString(), "127.0.0.1"])
        : ("sh", ["-c", $"sleep {seconds}"]);

    private static (string Exe, string[] Args) ReadStdinCommand() => OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "more"])
        : ("sh", ["-c", "cat"]);

    private static (string Exe, string[] Args) DumpEnvCommand() => OperatingSystem.IsWindows()
        ? ("cmd", ["/c", "set"])
        : ("sh", ["-c", "env"]);

    private static JobPaths CreateTempJob()
    {
        string dir = Directory.CreateTempSubdirectory("claustrum-job-").FullName;
        return new JobPaths("test-job", dir, Path.Combine(dir, "request.json"), Path.Combine(dir, "system.md"),
            Path.Combine(dir, "stdout.log"), Path.Combine(dir, "stderr.log"), Path.Combine(dir, "result.json"));
    }
}
