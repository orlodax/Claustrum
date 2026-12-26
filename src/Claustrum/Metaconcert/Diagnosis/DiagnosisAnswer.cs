namespace Claustrum.Metaconcert;

/// <summary>What the person answered to one pause, as typed: which of these a pause takes is <see cref="AnswerRules"/>' to say.</summary>
internal sealed record DiagnosisAnswer(string Pause)
{
    public bool Go { get; init; }

    public bool Stop { get; init; }

    public string? Hunch { get; init; }

    public string? Estimate { get; init; }

    /// <summary>A hypothesis' number, or <c>none</c>.</summary>
    public string? Test { get; init; }

    public string? SameAs { get; init; }

    /// <summary>What the member changed left the test what it was: its result counts.</summary>
    public bool AsWritten { get; init; }

    public bool AnotherTest { get; init; }

    public bool ChooseAgain { get; init; }

    public bool MapAgain { get; init; }

    public string? Answers { get; init; }
}
