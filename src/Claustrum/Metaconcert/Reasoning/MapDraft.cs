namespace Claustrum.Metaconcert;

/// <summary>The mapper's JSON as it came: any part may be missing. <see cref="MapPlan"/> is what is left of it once checked.</summary>
internal sealed record MapDraft(
    string? Title,
    string? Idea,
    MapDraftStep?[]? Steps,
    Dictionary<string, MapDraftPlace?>? Findings,
    string?[]?[]? Same);

internal sealed record MapDraftStep(string? Id, string? Name, string? Text, string? Who, string? Link);

internal sealed record MapDraftPlace(string? Name, string? Step);
