namespace Claustrum.Metaconcert;

/// <summary>
/// One test that ran: of which hypothesis (its number in that round's ranking), its statement, which a later round does not keep, what it
/// showed and, in <see cref="Seen"/>, what the member that ran it observed. A later test does not overwrite that.
/// </summary>
internal sealed record TestRun(int Round, int Number, string Statement, TestOutcome Outcome, string? Seen = null);
