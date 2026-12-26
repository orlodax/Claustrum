namespace Claustrum.Metaconcert;

/// <summary>A finding under an id nobody else in the run has, with its heading in the report and what the comparer quoted about it.</summary>
internal sealed record GroupedFinding(string Id, Finding Finding, FindingGroup Group, string Proof);
