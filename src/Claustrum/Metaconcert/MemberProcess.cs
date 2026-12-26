namespace Claustrum.Metaconcert;

/// <summary>
/// A process a run started, as recorded when it started: a member's backend, or with <see cref="Git"/> a git command, which is waited
/// for and never stopped. A pid alone proves nothing once it can be used again.
/// </summary>
internal sealed record MemberProcess(string Job, string Member, int Pid, DateTimeOffset Started, bool Git = false);
