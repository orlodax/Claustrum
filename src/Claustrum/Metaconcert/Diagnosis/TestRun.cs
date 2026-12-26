namespace Claustrum.Metaconcert;

/// <summary>One test that ran: of which hypothesis (its number in that round's ranking), its statement, which a later round does not keep, and what it showed.</summary>
internal sealed record TestRun(int Round, int Number, string Statement, TestOutcome Outcome);
