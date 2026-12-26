namespace Claustrum.Metaconcert;

/// <summary>A member of one step that is done with, as kept on disk: a run that goes on later does not pay for it again.</summary>
internal sealed record MemberResult(string Member, string Text, Dictionary<string, string> Pieces);
