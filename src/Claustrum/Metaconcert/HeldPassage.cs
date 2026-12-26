namespace Claustrum.Metaconcert;

/// <summary>
/// What of a held piece is about to reach a member word for word: which piece is held, which is being sent, and the passages as the sent one
/// spells them. For the person's eyes only, unlike <see cref="CopiedPassage"/>, which goes on a receipt and holds no words.
/// </summary>
internal sealed record HeldPassage(string Withheld, string SentIn, string[] Passages);
