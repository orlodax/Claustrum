namespace Claustrum.Metaconcert;

/// <summary>A member's backend process, as recorded when it started. A pid alone proves nothing once it can be used again.</summary>
internal sealed record MemberProcess(string Job, string Member, int Pid, DateTimeOffset Started);
