using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// A step the run cannot go past: the run keeps where it was, and `continue` tries what did not finish.
internal sealed class StepFailedException(RunStatus status, string message) : MetaconcertException(message)
{
    public RunStatus Status { get; } = status;
}
