namespace Claustrum.Metaconcert;

public sealed class MetaconcertException(string message, Exception? innerException = null) : Exception(message, innerException);
