namespace Claustrum.Metaconcert;

/// <summary>
/// What a person asks for. <paramref name="Language"/> null: the language of the material itself. <paramref name="NotMine"/>: somebody else wrote
/// the text, so nothing says "you". <paramref name="Repository"/>: where facts about a repository are checked, and nowhere else.
/// </summary>
internal sealed record ReasoningRequest(SourceText Source, string? Focus, string? Repository, string? Language, bool NotMine, string AgentName);
