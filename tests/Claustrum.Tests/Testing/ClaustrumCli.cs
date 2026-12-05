using System.Diagnostics;
using System.Text;

namespace Claustrum.Tests.Testing;

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// The real built `claustrum` binary run in a throwaway working directory, for the tests that need to
/// see an exit code, a stream or a pipe — what no in-process call observes. One instance owns one cwd
/// and one CLAUSTRUM_HOME; HOME/APPDATA point at that home too, so a developer's own user-level
/// `claustrum.json` can never change what a test resolves. A run that outlives its timeout is killed
/// rather than left behind.
/// </summary>
public sealed class ClaustrumCli(string cwdPrefix = "claustrum-cli-") : IDisposable
{
    private static readonly TimeSpan timeout = TimeSpan.FromSeconds(60);

    /// <summary>A temp directory named after the constructor's prefix, which may hold a space or non-ASCII characters on purpose.</summary>
    public string Cwd { get; } = Directory.CreateTempSubdirectory(cwdPrefix).FullName;

    /// <summary>A child on a machine a developer has already set up: <see cref="WriteUserConfig"/> has run, so the gated commands (#122) start.</summary>
    public static ClaustrumCli Initialized(string cwdPrefix = "claustrum-cli-")
    {
        ClaustrumCli cli = new(cwdPrefix);
        cli.WriteUserConfig();
        return cli;
    }

    public string Home { get; } = Directory.CreateTempSubdirectory("claustrum-cli-home-").FullName;

    /// <summary>Where a job would be minted; absent until some run creates one.</summary>
    public string JobsDirectory => Path.Combine(Home, "jobs");

    public string CastsDirectory => Path.Combine(Cwd, ".claustrum", "casts");

    /// <summary>Where this child's user config lives (HOME, and APPDATA on Windows, are both <see cref="Home"/>); absent until <see cref="WriteUserConfig"/>.</summary>
    public string UserConfigPath => UserConfig.PathFor(Home);

    /// <summary>Gives the child a user config (#122), so the commands that refuse an uninitialized machine run; every alias is answered unless <paramref name="json"/> says otherwise.</summary>
    public string WriteUserConfig(string json = UserConfig.Complete) => UserConfig.Write(Home, json);

    public void Dispose()
    {
        TempTree.Delete(Cwd);
        TempTree.Delete(Home);
    }

    /// <summary>
    /// A `.git` entry is all Config.Load looks for (GitRootLocator) before it reads `claustrum.json`,
    /// so this makes <see cref="Cwd"/> a config root without spawning git.
    /// </summary>
    public void MarkAsGitRoot() => Directory.CreateDirectory(Path.Combine(Cwd, ".git"));

    /// <param name="args">The command line, one element per argument.</param>
    /// <param name="stdin">Written to the child's standard input, which is then closed.</param>
    /// <param name="pathOverride">
    /// Replaces PATH for the child; an empty directory means no backend binary can be found on this
    /// machine, installed or not.
    /// </param>
    /// <param name="extraEnv">
    /// Set on the child after the defaults; a null value removes the variable instead, for a test that must
    /// not inherit one from the machine running it (CLAUDE_CONFIG_DIR).
    /// </param>
    /// <param name="workingDirectory">Override the child's cwd, for commands without a --cwd option.</param>
    public async Task<CliResult> RunAsync(string[] args, string stdin, string? pathOverride, IReadOnlyDictionary<string, string?>? extraEnv = null, string? workingDirectory = null)
    {
        string binary = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "claustrum.exe" : "claustrum");
        Assert.True(File.Exists(binary), $"built claustrum binary not found at '{binary}'");

        ProcessStartInfo startInfo = new()
        {
            FileName = binary,
            WorkingDirectory = workingDirectory ?? Cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            // The child always writes UTF-8 (ConsoleEncoding); left null, Windows decodes it with the console code page, and `→` or `…` arrive as mojibake.
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["CLAUSTRUM_HOME"] = Home;
        startInfo.Environment["HOME"] = Home;
        startInfo.Environment["APPDATA"] = Home;
        // #66: a gate run from inside a Claustrum job tree inherits CLAUSTRUM_PARENT_JOB, which would
        // enrol this child in that tree's budget ledger and turn its output red for the wrong reason.
        startInfo.Environment.Remove("CLAUSTRUM_PARENT_JOB");

        // The real paid probe is a house rule violation waiting to happen on a machine with a backend
        // logged in (CliEndToEndTests' own comment): every spawn here skips it.
        startInfo.Environment["CLAUSTRUM_SKIP_PROBE"] = "1";
        if (pathOverride is not null)
            startInfo.Environment["PATH"] = pathOverride;
        foreach ((string key, string? value) in extraEnv ?? new Dictionary<string, string?>())
            startInfo.Environment[key] = value;

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("claustrum failed to start");
        try
        {
            await process.StandardInput.WriteAsync(stdin);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The child exited before reading its input — its exit code and streams still answer.
        }

        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new CliResult(process.ExitCode, await stdout, await stderr);
    }
}
