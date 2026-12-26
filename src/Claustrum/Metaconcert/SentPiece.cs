namespace Claustrum.Metaconcert;

/// <summary>What the receipt says about a piece: which one, how big, and a hash to tell two runs apart. Never its text.</summary>
internal sealed record SentPiece(string Name, long Bytes, string Sha256);
