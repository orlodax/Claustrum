using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

/// <summary>
/// What came back from a member. <see cref="Pieces"/> are in the run's <see cref="PieceStore"/> already; <see cref="Text"/> is the whole
/// answer, for the person.
/// </summary>
internal sealed record MemberAnswer(MemberReceipt Receipt, string Text, string? Error, Dictionary<string, string> Pieces)
{
    public bool Succeeded => Receipt.Status is RunStatus.Success or RunStatus.SuccessWithIssues;
}
