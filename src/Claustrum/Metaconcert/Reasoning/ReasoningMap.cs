namespace Claustrum.Metaconcert;

/// <summary>What a finished run shows: the drawn page (<see cref="MapPage"/>) and the written report (<see cref="MapReport"/>) are two views of it.</summary>
internal sealed record ReasoningMap(MapPlan Plan, FindingSet Findings, ReasoningGaps Gaps, MapWords Words, string Language, string AgentName, bool NotMine = false)
{
    /// <summary>The sentences about the run as a whole.</summary>
    public string[] Notes() =>
    [
        .. Gaps.Silent.Where(reader => PlaceOf(reader) is null).Select(MissingSentence),
        .. Gaps.Garbled.Any(reader => PlaceOf(reader) is null) ? [Words.Unread] : Array.Empty<string>(),
        .. Gaps.Clipped ? [Words.Clipped] : Array.Empty<string>(),
        .. Gaps.Leaked ? [Words.Leaked] : Array.Empty<string>(),
        .. Plan.Drawn || Findings.All.Length == 0 ? Array.Empty<string>() : [Words.Undrawn],
    ];

    /// <summary>The sentences that belong under one heading, in place of "nothing found".</summary>
    public string[] NotesUnder(FindingGroup group) =>
    [
        .. Gaps.Silent.Where(reader => PlaceOf(reader) == group).Select(MissingSentence),
        .. Gaps.Garbled.Any(reader => PlaceOf(reader) == group) ? [Words.Unread] : Array.Empty<string>(),
        .. group == FindingGroup.Facts && Gaps.NothingToCheck ? [Words.Uncheckable] : Array.Empty<string>(),
        .. group == FindingGroup.Facts && Gaps.RepositoryNotNamed ? [Words.Norepo] : Array.Empty<string>(),
        .. group == FindingGroup.Facts && Gaps.LeftUnchecked ? [Words.Unchecked] : Array.Empty<string>(),
    ];

    /// <summary>False for a heading that is empty because nothing was compared: it would say the person had considered everything.</summary>
    public bool MayBeEmpty(FindingGroup group) => Gaps.Compared || group is not (FindingGroup.Absent or FindingGroup.Touched);

    // The conditions say what the idea needs, so the sentence is turned into one that says so.
    public string ClaimOf(GroupedFinding item) =>
        item.Finding is { IsCondition: true, Claim: { Length: > 0 } claim } ? $"{Words.Must} {char.ToLowerInvariant(claim[0])}{claim[1..]}" : item.Finding.Claim;

    private string MissingSentence(string reader) =>
        Words.Missing.GetValueOrDefault(reader) ?? Words.Missing["other"].Replace("{who}", reader, StringComparison.Ordinal);

    private static FindingGroup? PlaceOf(string reader) => reader switch
    {
        "mc-bias-reader" => FindingGroup.Bends,
        "mc-verifier" => FindingGroup.Facts,
        _ => null,
    };
}
