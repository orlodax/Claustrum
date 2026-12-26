namespace Claustrum.Metaconcert;

/// <summary>
/// How a step has the members' copy: on <see cref="Commit"/>, with the files of <see cref="Tree"/> where those are not the commit's own.
/// With <see cref="Kept"/> what a member changes there is the work and stays; without, the copy is put back after the step.
/// </summary>
internal sealed record CopyAt(string Commit, string? Tree = null, bool Kept = false);
