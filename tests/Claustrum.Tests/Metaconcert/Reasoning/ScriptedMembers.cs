using System.Collections.Concurrent;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;

namespace Claustrum.Tests.Metaconcert.Reasoning;

// The `claude` backend, answering each member from its own list: the last answer repeats, null is a run that failed. The process it starts
// only says the member's name, since Parse is told nothing else about whose output it reads.
internal sealed class ScriptedMembers : IBackend
{
    private readonly ConcurrentDictionary<string, int> asked = new(StringComparer.Ordinal);

    public Dictionary<string, string?[]> Answers { get; } = new(StringComparer.Ordinal)
    {
        ["mc-splitter"] =
        [
            """
            ### KIND
            A plan.
            ### PROBLEM
            People who work cannot come before six. [stated]
            ### CONSTRAINTS
            - One librarian.
            ### IDEA
            I1. Open on THURSDAY-MANGO evenings.
            (put forward by REMARK-PLUM)
            ### STATUS
            I1: human STATUS-FIG
            ### OTHER IDEAS
            none
            ### REASONS
            R1. Sixty people came REASON-LIME once.
            ### CLAIMS
            K1. "No permit is needed" [public]
            ### LEAK CHECK
            CLEAR
            Nothing gives it away.
            """,
        ],
        ["mc-explorer"] =
        [
            """
            ### WAYS
            **E1. Lend from a shop that closes late** - nobody has to come in.
            **E2. Ask those who stopped coming** - it may not be the hours.
            ### FACTORS
            **E3. The school holds the keys** - after six you depend on it.
            ### FIRST
            E2
            """,
        ],
        ["mc-critic"] =
        [
            """
            ### MUST BE TRUE
            **C1. Enough parents stay every week** - [bet] without them nobody opens.
            ### BREAKS WHERE
            **C2. Thirty come and nobody borrows a book** - the loans do not move.
            ### FIRST
            C1
            """,
        ],
        ["mc-precedent"] =
        [
            """
            ### PRECEDENTS
            **N1. Evening openings fade after one season** - they did in [a coastal town](https://example.org/evenings), with one librarian too.
            ### FIRST
            N1
            """,
        ],
        ["mc-premortem"] =
        [
            """
            ### WALK
            - One librarian - the librarian - works every late evening alone.
            ### WENT WRONG
            **P1. The librarian works every evening alone** - no relief is named, so the first illness closes the door.
            ### FIRST
            P1
            """,
        ],
        ["mc-ordinary-day"] =
        [
            """
            ### DAYS
            1. They read at home.
            ### SILENT
            **D1. Nobody knows whom to call when the heating fails** - the parents on duty send everybody home.
            ### FIRST
            D1
            """,
        ],
        ["mc-groundwork"] =
        [
            """
            ### GROUND
            1. The council's insurance.
            ### UNDERNEATH
            **G1. Nobody has asked whether the insurance covers parents** - after one fall the council closes the evenings.
            ### FIRST
            G1
            """,
        ],
        ["mc-bias-reader"] =
        [
            """
            ### MARKS
            **B1. One good evening stands for every week** (one vivid example)
            > "Sixty people came" [Why]

            Missing: the other evenings.
            ### FIRST
            B1
            ### DROPPED
            B2. The sister's town: only a mention.
            """,
        ],
        ["mc-verifier"] = ["### WRONG OR SHAKY\n**V1. A permit is needed** - false. The law says so.\n### FIRST\nV1\n### HOLDS\nnone"],
        ["mc-comparer"] =
        [
            """
            ### COVERAGE
            #### E1 absent
            Searched: shop

            #### E2 covered human
            > "We asked them" [U3]

            #### E3 touched human
            > "the school has the keys" [U1]

            #### C1 touched agent
            > "parents could do it" [A2]

            #### C2 absent
            Searched: loans

            #### P1 absent
            Searched: relief

            #### D1 absent
            Searched: heating

            #### G1 absent
            Searched: insurance

            #### N1 covered human
            > "we will count again in spring" [U4]
            """,
        ],
        ["mc-mapper"] =
        [
            """
            ### MAP
            ```json
            {
              "title": "The library on Thursdays",
              "idea": "Open the library on Thursday evenings.",
              "steps": [
                {"id": "s1", "name": "Closed too early", "text": "People who work cannot come.", "who": "human", "link": ""},
                {"id": "s2", "name": "Open in the evening", "text": "One evening a week.", "who": "agent-open", "link": "so"}
              ],
              "findings": {
                "E1": {"name": "A shop instead", "step": "s1"}, "E2": {"name": "Is it the hours?", "step": "s1"},
                "E3": {"name": "The school decides", "step": "s2"}, "C1": {"name": "Parents every week?", "step": "s2"},
                "C2": {"name": "Full room, no loans", "step": "s2"}, "B1": {"name": "One evening is not a habit", "step": "s2"},
                "V1": {"name": "A permit after all", "step": "s2"}, "P1": {"name": "No relief for the librarian", "step": "s2"},
                "D1": {"name": "Cold room, nobody to call", "step": "s2"}, "G1": {"name": "Does the insurance cover parents", "step": "s2"}, "N1": {"name": "It fades after a season", "step": "s2"}
              },
              "same": [["E2", "C2"]]
            }
            ```
            """,
        ],
    };

    /// <summary>What each member was asked, in the order they were started.</summary>
    public ConcurrentQueue<(string Member, string Brief, string Cwd)> Asked { get; } = [];

    /// <summary>The files each start was told to keep closed.</summary>
    public ConcurrentQueue<string[]> Closed { get; } = [];

    /// <summary>What a run that failed left as its message.</summary>
    public string Failure { get; set; } = "";

    /// <summary>Runs on the answer of the member it is given, before the run gets it.</summary>
    public Action<string>? BeforeAnswering { get; set; }

    public string Name => "claude";

    public bool CanSeal => true;

    public string BriefOf(string member) => Asked.Last(item => item.Member == member).Brief;

    public Task<Doctor> DetectAsync(BackendConfig? config, CancellationToken cancellationToken) => Task.FromResult(new Doctor(true, "/usr/bin/fake", "1.0.0", []));

    public ProcessSpec Build(ResolvedRun run)
    {
        Asked.Enqueue((run.Role.Name, run.Brief, run.Cwd));
        Closed.Enqueue(run.Role.Sealed?.ClosedFiles ?? []);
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
