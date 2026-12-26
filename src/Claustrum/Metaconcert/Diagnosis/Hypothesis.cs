namespace Claustrum.Metaconcert;

/// <summary>
/// One entry of a ranking, cut at its field labels and copied as it was written. <see cref="Code"/> is the member's own (<c>H2</c>);
/// <see cref="Number"/> is what the person chooses it by. A field the entry does not have is empty.
/// </summary>
internal sealed record Hypothesis(
    int Number,
    string Code,
    string Member,
    string Statement,
    string Mechanism,
    string Predicts,
    string Test,
    string Outcome,
    string Cost,
    string Prior);
