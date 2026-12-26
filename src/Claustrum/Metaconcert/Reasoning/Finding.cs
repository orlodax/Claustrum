namespace Claustrum.Metaconcert;

/// <summary>One finding as its reader wrote it. <see cref="IsCondition"/>: it says what the idea needs, not what is wrong with it.</summary>
internal sealed record Finding(string Id, string Reader, string Claim, string Text, bool IsCondition);
