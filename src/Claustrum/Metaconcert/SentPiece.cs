namespace Claustrum.Metaconcert;

/// <summary>
/// What the receipt says about a piece: which one, how big, and a hash to tell two runs apart. Never its text, nor the hash of one so
/// short (<c>it</c>, <c>I1: human</c>) that trying a few guesses would give it back.
/// </summary>
internal sealed record SentPiece(string Name, long Bytes, string? Sha256);
