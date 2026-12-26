using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

/// <summary>
/// One line of <c>receipts.jsonl</c>: what a member was given and what it cost. It outlives the run folder, so it holds names, sizes and counts and no
/// text of anybody's; the headings that went to nobody are counted for the same reason.
/// </summary>
internal sealed record MemberReceipt(
    string Member,
    string Model,
    RunStatus Status,
    SentPiece[] Sent,
    string[] Absent,
    CopiedPassage[] Copies,
    string[] Produced,
    string[] Missing,
    int UnroutedSections,
    string[] CutShort,
    double DurationSeconds,
    decimal? CostUsd);
