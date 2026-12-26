namespace Claustrum.Metaconcert;

// A step begins by putting the copy back, and the copy holds something nobody else does: it stops until the person has said so.
internal sealed class CopyHeldException(LooseWork held) : MetaconcertException($"the copy holds {held}, which this step would drop");
