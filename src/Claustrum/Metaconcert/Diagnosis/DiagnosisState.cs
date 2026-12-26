namespace Claustrum.Metaconcert;

/// <summary>
/// Where a run is, written after every step: <c>state.json</c> in its folder. No process is alive during a pause, so whatever the next one
/// needs is here or in a file beside it. It holds no held text: the hunch, the estimate and the quarantine are held pieces.
/// </summary>
internal sealed record DiagnosisState
{
    public string Run { get; init; } = "";

    /// <summary>The top of the person's checkout, where only the ledger is written.</summary>
    public string Repository { get; init; } = "";

    /// <summary>The commit the members' copy is cut from.</summary>
    public string Base { get; init; } = "";

    public string Report { get; init; } = "";

    public DateTimeOffset Started { get; init; }

    public DiagnosisStep Step { get; init; }

    public DiagnosisPause? Pause { get; init; }

    public int Pauses { get; init; }

    public int TimeoutSeconds { get; init; }

    /// <summary>One more for each map drawn again, after a builder found the one it was given wrong.</summary>
    public int Round { get; init; } = 1;

    /// <summary>One more for each test asked for, so that a repeated step does not reuse an earlier one's answers.</summary>
    public int Tries { get; init; }

    public Hypothesis[] Hypotheses { get; init; } = [];

    /// <summary>The round <see cref="Hypotheses"/> were written in: a later one may have drawn its map and no ranking yet.</summary>
    public int RankedRound { get; init; }

    /// <summary>The number of the hypothesis being tested or built.</summary>
    public int? Chosen { get; init; }

    public bool EarlierClaim { get; init; }

    /// <summary>The person has said which hypothesis of this round says the same as theirs, or that none does.</summary>
    public bool Matched { get; init; }

    public int? SameAs { get; init; }

    public TestRun[] Tests { get; init; } = [];

    /// <summary>The held passages the person let through, and those the current question asks about.</summary>
    public string[] Allowed { get; init; } = [];

    public string[] Asking { get; init; } = [];

    /// <summary>What went otherwise than planned, for the ledger.</summary>
    public string[] Defects { get; init; } = [];

    public string? Commit { get; init; }

    /// <summary>The branch the change is on, or is meant for while there is none.</summary>
    public string Branch { get; init; } = "";

    /// <summary>A builder has been started on the copy, which may so hold a change that is nowhere else.</summary>
    public bool Built { get; init; }

    /// <summary>What git said when it refused the builder's change, which then is in the copy and on no branch.</summary>
    public string? CommitFailure { get; init; }

    /// <summary>The files of the copy as the commit step left them, as a tree: the builder's change where git refused it, what a hook added where not.</summary>
    public string? Left { get; init; }

    public string? Ended { get; init; }

    public string? Failure { get; init; }

    /// <summary>What the current question is about, as a member or git said it.</summary>
    public string? Why { get; init; }

    /// <summary>What the member that ran the test observed, for the question about a test that gave no result.</summary>
    public string? Seen { get; init; }

    /// <summary>The result of a test its member says it changed, which counts only if the person says so.</summary>
    public TestRun? Doubted { get; init; }

    /// <summary>Codes a ranking names and no readable entry carries.</summary>
    public string[] Unread { get; init; } = [];

    public bool LedgerWritten { get; init; }

    public const string Reconciled = "reconcile";
}
