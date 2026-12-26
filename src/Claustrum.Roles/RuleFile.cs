namespace Claustrum.Roles;

/// <summary>
/// One rule file of a repository, as read behind the fence. <see cref="Text"/> is its content, cut at the cap and then saying so, and empty for
/// an empty file; it is null when the file is not there (<see cref="Present"/>) or was not read, and then <see cref="NotRead"/> says why.
/// </summary>
public sealed record RuleFile(string Name, bool Present, string? Text = null, string? NotRead = null);
