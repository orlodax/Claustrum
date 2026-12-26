using System.Security.Cryptography;
using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Process;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// A person's repository, their Claustrum home and a run of the whole path on the members built into the binary, answered by ScriptedCrew.
internal sealed class DiagnosisFixture : IDisposable
{
    private readonly List<string> progress = [];

    public DiagnosisFixture()
    {
        Root = Directory.CreateTempSubdirectory("claustrum-diagnosis-").FullName;
        Home = Directory.CreateDirectory(Path.Combine(Root, "home")).FullName;
        Repo = Directory.CreateDirectory(Path.Combine(Root, "repo")).FullName;
        Platform = new HomeRedirectPlatform(Home);
        TestGit.Init(Repo);
        Write("total.sh", Answers.Broken);
        Write("bug.md", Answers.Report);
        Write("AGENTS.md", "# Rules\nKeep scripts POSIX. CONVENTION-ROWAN\n");
        TestGit.CommitAll(Repo, "the program");
        // A branch of the person's with something else in it: a reset or a commit that reached it would show.
        TestGit.Run(Repo, "switch", "-q", "-c", "release");
        Write("release.txt", "released\n");
        TestGit.CommitAll(Repo, "a release");
        TestGit.Run(Repo, "switch", "-q", "main");
        Base = TestGit.Head(Repo);
    }

    public string Root { get; }

    public string Home { get; }

    public string Repo { get; }

    public string Base { get; }

    public HomeRedirectPlatform Platform { get; }

    public ScriptedCrew Crew { get; } = new();

    public string RunId { get; private set; } = "";

    public string Pause { get; private set; } = "";

    public string[] Progress
    {
        get
        {
            lock (progress)
                return [.. progress];
        }
    }

    public string RunPath => Path.Combine(Home, ".claustrum", "metaconcert", RunId);

    public string Copy => DiagnosisWorktree.PathFor(Platform, RunId, State().Repository);

    public string Ledger => Path.Combine(Repo, ".metaconcert", "ledger.md");

    public DiagnosisStore Store => new(Folder);

    public RunFolder Folder => RunFolder.Open(Platform, RunId) ?? throw new InvalidOperationException("the run has no folder");

    public DiagnosisState State() => Store.Load();

    public void Dispose() => TempTree.Delete(Root);

    public void Write(string relative, string text)
    {
        string path = Path.Combine(Repo, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? Repo);
        File.WriteAllText(path, text);
    }

    public DiagnosisPath NewPath()
    {
        Runner runner = new(Platform, new BackendRegistry([Crew]), new ProcessRunner(Platform));
        return new DiagnosisPath(Platform, runner, backendConfig: null, line =>
        {
            lock (progress)
                progress.Add(line);
        });
    }

    public async Task<DiagnosisOutcome> StartAsync(MemberLibrary? library = null, string report = "bug.md")
    {
        DiagnosisOutcome outcome = await NewPath().StartAsync(
            new DiagnosisRequest(Path.Combine(Repo, report), Repo, 60), library ?? MemberLibrary.Embedded(), TestContext.Current.CancellationToken);
        RunId = outcome.Text.Split(' ', 3)[1].TrimEnd(',');
        Pause = State().Pause?.Id ?? "";
        return outcome;
    }

    /// <summary>Answers the pause the run waits on.</summary>
    public async Task<DiagnosisOutcome> AnswerAsync(Func<DiagnosisAnswer, DiagnosisAnswer> says, CancellationToken? cancellation = null)
    {
        DiagnosisOutcome outcome = await NewPath().AnswerAsync(RunId, says(new DiagnosisAnswer(Pause)), null, cancellation ?? TestContext.Current.CancellationToken);
        Refresh();
        return outcome;
    }

    public async Task<DiagnosisOutcome> ContinueAsync()
    {
        DiagnosisOutcome outcome = await NewPath().ContinueAsync(RunId, null, TestContext.Current.CancellationToken);
        Refresh();
        return outcome;
    }

    public Task<string> ForgetAsync(bool discard = false) => NewPath().ForgetAsync(RunId, discard, TestContext.Current.CancellationToken);

    private void Refresh()
    {
        if (Directory.Exists(RunPath))
            Pause = State().Pause?.Id ?? Pause;
    }

    /// <summary>Start, "go" with what the person suspects, and so on to the choice of a hypothesis.</summary>
    public async Task<DiagnosisOutcome> ToTheChoiceAsync(string? hunch = "HUNCH-MANGO it is the loop", string? estimate = "ESTIMATE-SLOE one hour")
    {
        await StartAsync();
        DiagnosisOutcome outcome = await AnswerAsync(answer => answer with { Go = true, Hunch = hunch, Estimate = estimate });
        AssertWaitsOn(PauseKind.Choose, outcome);
        return outcome;
    }

    /// <summary>On from there to the last stop before files change: the first hypothesis, its test left standing.</summary>
    public async Task<DiagnosisOutcome> ToTheQuestionsAsync()
    {
        await ToTheChoiceAsync();
        DiagnosisOutcome outcome = await AnswerAsync(answer => answer with { Test = "1", SameAs = "2" });
        AssertWaitsOn(PauseKind.Questions, outcome);
        return outcome;
    }

    public void AssertWaitsOn(PauseKind kind, DiagnosisOutcome outcome)
    {
        Assert.True(outcome.Waiting, outcome.Text);
        Assert.Equal(kind, State().Pause?.Kind);
    }

    /// <summary>Everything the person has that a run must leave as it was: files, index, branches, HEAD. `.metaconcert` and the run's branches apart.</summary>
    public string Checkout()
    {
        IEnumerable<string> files = Directory.EnumerateFiles(Repo, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Repo, path).Replace('\\', '/'))
            .Where(path => !path.StartsWith(".git/", StringComparison.Ordinal) && !path.StartsWith(".metaconcert/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => $"{path} {Hash(path)}");
        string[] branches = [.. TestGit.Run(Repo, "for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/tags", "refs/stash")
            .Split('\n').Where(line => !line.StartsWith("refs/heads/metaconcert", StringComparison.Ordinal))];
        return string.Join('\n',
        [
            .. files,
            $"index {Hash(".git/index")}",
            $"HEAD {File.ReadAllText(Path.Combine(Repo, ".git", "HEAD")).Trim()}",
            .. branches,
        ]);

        string Hash(string relative) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Repo, relative))));
    }
}
