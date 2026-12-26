using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

/// <summary>An open run: its folder, what it keeps there, who is in it, and the copy of the repository they work in.</summary>
internal sealed record DiagnosisContext(IPlatform Platform, RunFolder Folder, DiagnosisStore Store, DiagnosisRoster Roster, DiagnosisWorktree Tree);
