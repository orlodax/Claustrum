using System.Collections.Concurrent;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The `claude` backend for the members of a diagnosis, each answering from its own list: the last answer repeats, null is a run that
// failed. What a member does in its folder is `Does`, run as it is started.
internal sealed class ScriptedCrew : IBackend
{
    private readonly ConcurrentDictionary<string, int> asked = new(StringComparer.Ordinal);

    public Dictionary<string, string?[]> Answers { get; } = new(StringComparer.Ordinal)
    {
        ["mc-observer"] = [Diagnosis.Answers.Brief],
        ["mc-cartographer"] = [Diagnosis.Answers.Map],
        ["mc-signature"] = [Diagnosis.Answers.Signature],
        ["mc-diagnostician"] = [Diagnosis.Answers.Ranking],
        ["mc-historian"] = [Diagnosis.Answers.Forecast],
        ["mc-falsify"] = [Diagnosis.Answers.Observed("P")],
        ["mc-oracle"] = [Diagnosis.Answers.Criteria],
        ["mc-builder"] = [Diagnosis.Answers.Built],
        ["mc-adversary"] = [Diagnosis.Answers.Findings],
    };

    public ConcurrentDictionary<string, Action<string>> Does { get; } = new(StringComparer.Ordinal)
    {
        ["mc-builder"] = cwd => File.WriteAllText(Path.Combine(cwd, "total.sh"), Diagnosis.Answers.Fixed),
    };

    /// <summary>What each member was sent, in the order they were started.</summary>
    public ConcurrentQueue<(string Member, string Brief, string Cwd, string[] Closed)> Asked { get; } = [];

    /// <summary>What a run that failed left as its message.</summary>
    public string Failure { get; set; } = "";

    /// <summary>Runs on the answer of the member it is given, before the run gets it.</summary>
    public Action<string>? BeforeAnswering { get; set; }

    public string Name => "claude";

    public bool CanSeal => true;

    public string[] Briefs(string member) => [.. Asked.Where(item => item.Member == member).Select(item => item.Brief)];

    public int Times(string member) => Briefs(member).Length;

    public string Cwd(string member) => Asked.Last(item => item.Member == member).Cwd;

    public Task<Doctor> DetectAsync(BackendConfig? config, CancellationToken cancellationToken) => Task.FromResult(new Doctor(true, "/usr/bin/fake", "1.0.0", []));

    public ProcessSpec Build(ResolvedRun run)
    {
        Asked.Enqueue((run.Role.Name, run.Brief, run.Cwd, run.Role.Sealed?.ClosedFiles ?? []));
        if (Does.TryGetValue(run.Role.Name, out Action<string>? does))
            does(run.Cwd);
        return OperatingSystem.IsWindows()
            ? new ProcessSpec("cmd", ["/c", $"echo {run.Role.Name}"], run.Cwd, run.Env, [])
            : new ProcessSpec("sh", ["-c", $"echo {run.Role.Name}"], run.Cwd, run.Env, []);
    }

    public ParsedOutput Parse(string stdout, string stderr, int exitCode)
    {
        string member = stdout.Trim();
        BeforeAnswering?.Invoke(member);
        string?[] answers = Answers[member];
        string? answer = answers[Math.Min(asked.AddOrUpdate(member, 0, (_, times) => times + 1), answers.Length - 1)];
        return new ParsedOutput(answer?.ReplaceLineEndings("\n") ?? Failure, null, 0.01m, null, [], null, IsError: answer is null);
    }
}
