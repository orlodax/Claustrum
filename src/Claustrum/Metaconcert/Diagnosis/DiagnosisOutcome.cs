using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

/// <summary>
/// What one process of a run leaves for the person: the text to print, whether it waits for an answer, and how it went.
/// <see cref="Discard"/> says the run folder goes too, once nothing holds it.
/// </summary>
internal sealed record DiagnosisOutcome(string Text, bool Waiting, RunStatus Status, bool Discard = false);
