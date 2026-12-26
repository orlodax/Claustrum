using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The built binary, one process a command, against a stand-in `claude`: exit codes, signals, and a claustrum killed while a member runs.
public sealed class DiagnosisCliTests : IDisposable
{
    // Answers by member name, taken from the sealed start's own arguments. `do/<member>` is what it does first; `$n` counts its starts.
    private const string StandIn = """
        #!/bin/sh
        root=$(dirname "$0")
        prev=''; prompt=''; tools=''
        for a in "$@"; do
          [ "$prev" = '--system-prompt-file' ] && prompt="$a"
          [ "$prev" = '--tools' ] && tools="$a"
          prev="$a"
        done
        [ -z "$prompt" ] && { echo '2.1.358 (Claude Code)'; exit 0; }
        member=$(printf '%s' "$prompt" | sed -n 's|.*/jobs/[0-9]*-\([a-z-]*\)/.*|\1|p')
        cat > /dev/null
        echo "$member" >> "$root/calls"
        n=$(grep -cx "$member" "$root/calls")
        list=$(printf '%s' "$tools" | sed 's/[^,][^,]*/"&"/g')
        printf '{"type":"system","subtype":"init","claude_code_version":"2.1.358","tools":[%s],"mcp_servers":[],"plugins":[]}\n' "$list"
        [ -f "$root/do/$member" ] && . "$root/do/$member"
        cat "$root/answers/$member"

        """;

    // Records itself and a child, then stays: what a member left running by a killed claustrum looks like.
    private const string Hang = """
        if [ "$n" = 1 ]; then
          sleep 60 & echo $! > "$root/child"
          echo $$ > "$root/alive"
          wait
          echo late >> total.sh
        fi
        """;

    private readonly string root = Directory.CreateTempSubdirectory("claustrum-diagnosis-cli-").FullName;
    private readonly string home;
    private readonly string repo;
    private readonly DateTime began = DateTime.Now;
    private string id = "";

    public DiagnosisCliTests()
    {
        home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "answers"));
        Directory.CreateDirectory(Path.Combine(root, "do"));
        TestGit.Init(repo);
        File.WriteAllText(Path.Combine(repo, "total.sh"), Answers.Broken);
        File.WriteAllText(Path.Combine(repo, "bug.md"), Answers.Report);
        TestGit.CommitAll(repo, "the program");
        File.WriteAllText(Path.Combine(root, "fixed.sh"), Answers.Fixed);

        ScriptedCrew defaults = new();
        foreach ((string member, string?[] answers) in defaults.Answers)
            Answer(member, answers[0] ?? "");
        Does("mc-builder", "cp \"$root/fixed.sh\" total.sh");
    }

    private string RunFolderPath => Path.Combine(home, "metaconcert", id);

    public void Dispose()
    {
        // Whatever a failed test left sleeping.
        foreach (int pid in new[] { Recorded("alive"), Recorded("child") }.Where(pid => pid > 0))
            Stop(pid);
        TempTree.Delete(root);
    }

    [Fact]
    public async Task EveryPauseExitsSevenTheEndZeroAndARefusedAnswerTwoAsync()
    {
        CliResult start = await StartAsync();
        Assert.Equal(7, start.ExitCode);
        Assert.Contains($"claustrum metaconcert answer {id} --pause p1 --go", start.Stdout, StringComparison.Ordinal);

        Assert.Equal(7, (await AnswerAsync("p1", "--go", "--hunch", "HUNCH-MANGO it is the loop")).ExitCode);
        Assert.Equal(2, (await AnswerAsync("p2", "--test", "7")).ExitCode);
        Assert.Equal(7, (await AnswerAsync("p2", "--test", " 1 ", "--same-as", "NONE")).ExitCode);
        Assert.Equal(7, (await CliAsync("show", id)).ExitCode);

        CliResult done = await AnswerAsync("p3", "--go", "--answers", "PRINT-ZERO print zero");

        Assert.True(done.ExitCode == 0, done.Stdout + done.Stderr);
        Assert.Contains("is done. Nothing is required of you.", done.Stdout, StringComparison.Ordinal);
        Assert.Contains("PRINT-ZERO", await File.ReadAllTextAsync(Path.Combine(RunFolderPath, "pieces", "decision.md"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        CliResult again = await AnswerAsync("p3", "--go");
        Assert.Equal(2, again.ExitCode);
        Assert.Contains("was answered already, and the run is over", again.Stderr, StringComparison.Ordinal);
        Assert.Equal(0, (await CliAsync("continue", id)).ExitCode);
        Assert.Equal(0, (await CliAsync("show", id)).ExitCode);
        Assert.Equal(0, (await CliAsync("forget", id)).ExitCode);
        CliResult gone = await CliAsync("forget", id);
        Assert.Equal(2, gone.ExitCode);
        Assert.Contains($"no such run: {id}", gone.Stderr, StringComparison.Ordinal);
    }

    // A claustrum killed leaves its member running: it is stopped, its child with it, before anybody else works in that copy.
    [Fact]
    public async Task ABuilderThatOutlivedAKilledRunIsStoppedBeforeTheNextOneStartsAsync()
    {
        Does("mc-builder", $"{Hang}\ncp \"$root/fixed.sh\" total.sh");
        await StartAsync();
        await AnswerAsync("p1", "--go");
        await AnswerAsync("p2", "--test", "1", "--same-as", "none");

        await KillOnceHangingAsync(["metaconcert", "answer", id, "--pause", "p3", "--go"], () => true);
        int member = Recorded("alive");
        int child = Recorded("child");
        Assert.True(Alive(member), "the member ended with its claustrum, so there is nothing to test");

        CliResult on = await CliAsync("continue", id);

        Assert.True(on.ExitCode == 0, on.Stdout + on.Stderr);
        Assert.Contains($"mc-builder: stopped process {member}, left running by an interrupted claustrum", on.Stderr, StringComparison.Ordinal);
        await GoneAsync(member);
        await GoneAsync(child);
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(repo, "show", $"metaconcert/{id}:total.sh"));
        Assert.Equal(2, Calls("mc-builder"));
    }

    // What an interrupted builder left is in the copy alone: building again drops it, so it is done only on the person's word.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABuildRepeatedAfterAKillIsRefusedWhileTheCopyHoldsWorkAsync(bool committed)
    {
        string commit = committed ? "git commit -q -a -m by-the-builder; git rev-parse HEAD > \"$root/sha\"" : ":";
        Does("mc-builder", $"""
            if [ "$n" = 1 ]; then
              echo half >> total.sh
              {commit}
              sleep 60 & echo $! > "$root/child"
              echo $$ > "$root/alive"
              wait
            fi
            cp "$root/fixed.sh" total.sh
            """);
        await StartAsync();
        await AnswerAsync("p1", "--go");
        await AnswerAsync("p2", "--test", "1", "--same-as", "none");
        await KillOnceHangingAsync(["metaconcert", "answer", id, "--pause", "p3", "--go"], () => true);
        // Either way of naming it will do: how many files or which one, the commit by any abbreviation of seven or more.
        string there = committed
            ? (await File.ReadAllTextAsync(Path.Combine(root, "sha"), TestContext.Current.CancellationToken))[..7]
            : "1 file|total\\.sh";

        CliResult shown = await CliAsync("show", id);
        CliResult refused = await CliAsync("continue", id);

        Assert.Matches(there, shown.Stdout);
        Assert.Contains("--discard-change", shown.Stdout, StringComparison.Ordinal);
        // One command to go on: the plain one would be refused.
        Assert.DoesNotContain($"continue {id}\n", shown.Stdout.ReplaceLineEndings("\n") + "\n", StringComparison.Ordinal);
        Assert.True(refused.ExitCode != 0, refused.Stdout + refused.Stderr);
        Assert.Matches(there, refused.Stdout + refused.Stderr);
        Assert.Contains("--discard-change", refused.Stdout + refused.Stderr, StringComparison.Ordinal);
        Assert.Equal(1, Calls("mc-builder"));

        CliResult on = await CliAsync("continue", id, "--discard-change");

        Assert.True(on.ExitCode == 0, on.Stdout + on.Stderr);
        Assert.Equal(2, Calls("mc-builder"));
        Assert.Equal(Answers.Fixed.TrimEnd(), TestGit.Run(repo, "show", $"metaconcert/{id}:total.sh"));
    }

    [Theory]
    [InlineData("mc-observer")]
    [InlineData("mc-signature")]
    public async Task ARunKilledDuringAStepGoesOnAndDoesNotPayAgainForWhatFinishedAsync(string hanging)
    {
        Does(hanging, Hang.Replace("echo late >> total.sh", ":", StringComparison.Ordinal));
        await StartAsync();
        // The map step's two members run side by side: the kill comes once the other's answer is on disk.
        string other = Path.Combine(RunFolderPath, "done", "map-1", "mc-cartographer.json");

        await KillOnceHangingAsync(["metaconcert", "answer", id, "--pause", "p1", "--go"], () => hanging == "mc-observer" || File.Exists(other));
        CliResult on = await CliAsync("continue", id);

        Assert.True(on.ExitCode == 7, on.Stdout + on.Stderr);
        Assert.Contains("which hypothesis to test", on.Stdout, StringComparison.Ordinal);
        Assert.Equal(2, Calls(hanging));
        Assert.Equal(1, Calls("mc-cartographer"));
        Assert.Equal(hanging == "mc-observer" ? 2 : 1, Calls("mc-observer"));
    }

    [Fact]
    public async Task CtrlCEndsWith130AndContinueGoesOnAsync()
    {
        FakeClaude.RequirePosixShell();
        Does("mc-observer", "if [ \"$n\" = 1 ]; then echo $$ > \"$root/alive\"; sleep 60; fi");
        await StartAsync();
        using RunningCli cli = new(Binary, repo, home, RealPath, ["metaconcert", "answer", id, "--pause", "p1", "--go"]);
        CancellationToken token = TestContext.Current.CancellationToken;
        await cli.WaitUntilAsync(() => Recorded("alive") > 0, "the member never started", TimeSpan.FromSeconds(30), token);
        if (cli.IgnoresSignal(2))
            Assert.Skip("SIGINT is ignored by whatever started the tests.");

        await cli.SendSigintAsync(token);

        Assert.Equal(130, await cli.WaitForExitAsync(TimeSpan.FromSeconds(30), token));
        Assert.Contains($"cancelled; `claustrum metaconcert continue {id}` goes on", cli.Stderr, StringComparison.Ordinal);
        await GoneAsync(Recorded("alive"));
        Assert.Equal(7, (await CliAsync("continue", id)).ExitCode);
        Assert.Equal(2, Calls("mc-observer"));
    }

    // A terminal's Ctrl-C reaches git and its hook too: that is a cancel and no refusal of the commit.
    [Fact]
    public async Task CtrlCDuringACommitHookIsNoRefusalAndContinueCommitsAsync()
    {
        FakeClaude.RequirePosixShell();
        TestGit.WriteHook(repo, "pre-commit", $"if [ ! -f '{root}/hooked' ]; then touch '{root}/hooked'; sleep 30; fi");
        await StartAsync();
        await AnswerAsync("p1", "--go");
        await AnswerAsync("p2", "--test", "1", "--same-as", "none");
        CancellationToken token = TestContext.Current.CancellationToken;
        using RunningCli cli = new(Binary, repo, home, RealPath, ["metaconcert", "answer", id, "--pause", "p3", "--go"], newSession: true);
        await cli.WaitUntilAsync(() => File.Exists(Path.Combine(root, "hooked")), "the hook never ran", TimeSpan.FromSeconds(30), token);
        if (cli.IgnoresSignal(2))
            Assert.Skip("SIGINT is ignored by whatever started the tests.");

        await cli.SendGroupSignalAsync("INT", token);

        int exit = await cli.WaitForExitAsync(TimeSpan.FromSeconds(30), token);
        Assert.True(exit == 130, cli.Stdout + cli.Stderr);
        CliResult on = await CliAsync("continue", id);
        Assert.True(on.ExitCode == 0, on.Stdout + on.Stderr);
        Assert.Contains($"The change is on the branch metaconcert/{id}", on.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, Calls("mc-builder"));
    }

    // The reason goes to the terminal, the report and the ledger: never what the member wrote, which holds what is being examined.
    [Theory]
    [InlineData("printf '%s\\n' '{\"type\":\"assistant\",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"MEMBER-WORDS\"}]}}'; exit 1")]
    [InlineData("cat \"$root/answers/$member\"; exit 1")]
    [InlineData("printf '%s\\n' '{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"MEMBER-WORDS so far\"}'; exit 0")]
    public async Task AFailureReasonInTheLedgerNeverCarriesWhatTheMemberWroteAsync(string dies)
    {
        Answer("mc-signature", "MEMBER-WORDS the report says the rounding step drops a cent.\nsecond line");
        Does("mc-signature", dies);
        await StartAsync();

        CliResult choice = await AnswerAsync("p1", "--go");
        CliResult over = await AnswerAsync("p2", "--stop");

        Assert.Contains("mc-signature: failed:", choice.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("MEMBER-WORDS", choice.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("MEMBER-WORDS", over.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("MEMBER-WORDS", await File.ReadAllTextAsync(Path.Combine(repo, ".metaconcert", "ledger.md"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    private static string Binary => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "claustrum.exe" : "claustrum");

    private static string RealPath => Environment.GetEnvironmentVariable("PATH") ?? "";

    private void Answer(string member, string text) => File.WriteAllText(
        Path.Combine(root, "answers", member),
        JsonSerializer.Serialize(new { type = "result", subtype = "success", is_error = false, total_cost_usd = 0.01m, result = text.ReplaceLineEndings("\n") }) + "\n");

    private void Does(string member, string script) => File.WriteAllText(Path.Combine(root, "do", member), script.ReplaceLineEndings("\n") + "\n");

    private int Calls(string member) => File.ReadAllLines(Path.Combine(root, "calls")).Count(line => line == member);

    private int Recorded(string name)
    {
        string path = Path.Combine(root, name);
        return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture, out int pid) ? pid : 0;
    }

    private async Task<CliResult> StartAsync()
    {
        FakeClaude.RequirePosixShell();
        string script = Path.Combine(root, "claude.sh");
        await File.WriteAllTextAsync(script, StandIn.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        UserConfig.Write(home, FakeClaude.ConfigJson(script));

        CliResult start = await CliAsync("diagnosis", "bug.md");
        Assert.True(start.ExitCode == 7, start.Stdout + start.Stderr);
        id = start.Stdout.Split(' ', 3)[1].TrimEnd(',');
        return start;
    }

    private Task<CliResult> AnswerAsync(string pause, params string[] answer) => CliAsync(["answer", id, "--pause", pause, .. answer]);

    private async Task<CliResult> CliAsync(params string[] args)
    {
        using RunningCli cli = new(Binary, repo, home, RealPath, ["metaconcert", .. args]);
        int exit = await cli.WaitForExitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        return new CliResult(exit, cli.Stdout, cli.Stderr);
    }

    // `kill -9` of claustrum alone: nothing it started is told.
    private async Task KillOnceHangingAsync(string[] args, Func<bool> ready)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using RunningCli cli = new(Binary, repo, home, RealPath, args);
        await cli.WaitUntilAsync(() => Recorded("alive") > 0 && ready(), "the member never hung", TimeSpan.FromSeconds(30), token);
        await cli.SendSignalAsync("KILL", token);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!cli.HasExited)
            await Task.Delay(25, limit.Token);
    }

    private static bool Alive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task GoneAsync(int pid)
    {
        for (int tries = 0; Alive(pid) && tries < 200; tries++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(Alive(pid), $"process {pid} is still alive");
    }

    // Only one this test started: a pid can be used again.
    private void Stop(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.StartTime >= began.AddSeconds(-5))
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone, or not ours to look at.
        }
    }
}
