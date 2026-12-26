using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

/// <summary>What became of one member of a step: its kept result, or why there is none. <see cref="NotStarted"/>: there was nothing to send it.</summary>
internal sealed record CrewAnswer(MemberFile Member, MemberResult? Result, string? Failure, RunStatus Status, bool NotStarted = false);
