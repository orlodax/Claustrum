namespace Claustrum.Roles;

// The root the rules are read under: its real path (Unix walks from it) and, on Windows, the OS's final spelling of it
// that a handle's own final path is judged against (null when the OS cannot place it: nothing is read).
internal sealed record RuleRoot(string Real, string? FinalSpelling);
