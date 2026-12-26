namespace Claustrum.Metaconcert;

/// <summary>What this run could not say, for the person. An empty heading must never be mistaken for a clean one.</summary>
internal sealed record ReasoningGaps
{
    /// <summary>The members whose part is missing: no answer, or one that holds nothing a reader of it could use.</summary>
    public string[] Silent { get; init; } = [];

    /// <summary>The readers of whose findings some could not be read.</summary>
    public string[] Garbled { get; init; } = [];

    /// <summary>The problem still gave the idea away after the second split.</summary>
    public bool Leaked { get; init; }

    /// <summary>The splitter did not say whether the problem gives the idea away. For the ledger: the copied passages were looked for all the same.</summary>
    public bool LeakUnstated { get; init; }

    /// <summary>A section of the split was cut short or missing after the second try.</summary>
    public bool Clipped { get; init; }

    /// <summary>Whether everything that should have been compared with the text was: only then can "not considered" be empty.</summary>
    public bool Compared { get; init; } = true;

    public bool NothingToCheck { get; init; }

    public bool RepositoryNotNamed { get; init; }

    /// <summary>The checker could not settle a claim it was meant to.</summary>
    public bool LeftUnchecked { get; init; }
}
