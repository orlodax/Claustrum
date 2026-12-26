namespace Claustrum.Metaconcert;

/// <summary>
/// The split the readers work on. <see cref="Missing"/>: sections it left out, which their readers do without. <see cref="Clipped"/>: a reader may
/// have had only a part of what belongs to it.
/// </summary>
internal sealed record ReasoningSplit(MemberAnswer Answer, int Tries, bool Leaked, bool LeakUnstated, string[] Missing, bool Clipped);
