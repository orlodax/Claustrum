namespace Claustrum.Metaconcert;

/// <summary>
/// One member's message and where each part of it came from. <see cref="Files"/> maps a file to copy to its place in the member's room;
/// <see cref="Absent"/> are the names the member receives that this run does not have.
/// </summary>
internal sealed record ComposedMessage(string Text, SentPiece[] Sent, Dictionary<string, string> Files, string[] Absent, CopiedPassage[] Copies);
