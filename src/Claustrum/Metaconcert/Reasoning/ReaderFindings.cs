namespace Claustrum.Metaconcert;

/// <summary>
/// What one reader found, and the finding it puts first. <see cref="Answered"/> is false for an answer that is none: no finding, and none of the
/// sections one would be in. <see cref="Garbled"/>: it names or starts a finding that could not be read. Neither may pass for "found nothing".
/// </summary>
internal sealed record ReaderFindings(Finding[] Findings, string? First, bool Answered, bool Garbled)
{
    /// <summary>The first word above every section was the alarm a contract asks for: the problem gave the idea away.</summary>
    public bool SaysLeak { get; init; }

    /// <summary>What a checker says holds, and what it lists as not checked. Empty for every other reader.</summary>
    public string Holds { get; init; } = "";

    public string NotChecked { get; init; } = "";
}
