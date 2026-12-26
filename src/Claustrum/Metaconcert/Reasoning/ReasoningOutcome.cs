using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

/// <summary>
/// How a run ended. A success with no <see cref="Map"/> found nothing to examine; <see cref="Answered"/> are the members that did their part.
/// </summary>
internal sealed record ReasoningOutcome(RunStatus Status, string? Error, ReasoningMap? Map, string[] Answered, int Splits);
