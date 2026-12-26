namespace Claustrum.Metaconcert;

public class MetaconcertException(string message, Exception? innerException = null) : Exception(message, innerException)
{
    // Filled when a member was not started because its message repeats a held passage: a path that can ask the person does.
    internal HeldPassage[] Held { get; init; } = [];
}
