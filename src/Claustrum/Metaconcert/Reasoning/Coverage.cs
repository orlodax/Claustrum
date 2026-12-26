namespace Claustrum.Metaconcert;

/// <summary>What the comparer says of one finding: <c>absent</c>, <c>touched</c> or <c>covered</c>, by whom, and the quotes that show it.</summary>
internal sealed record Coverage(string Label, bool ByAgent, string Proof);
