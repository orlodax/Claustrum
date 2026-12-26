using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert;

public sealed class OutputCutterTests
{
    private readonly MemberFile member = TestMembers.Splitting();

    [Fact]
    public void EachPieceIsItsSectionCopiedAsItIs()
    {
        CutOutput cut = OutputCutter.Cut(member, "Preamble.\n\n### PROBLEM\nLine one.\n\n  indented | kept\n\n### IDEA\n1. Do it.\n\n### QUARANTINE (withheld)\nA hunch.\n\n### LEAK CHECK\nCLEAR\n");

        Assert.Equal("Line one.\n\n  indented | kept", cut.Pieces["problem"]);
        Assert.Equal("1. Do it.", cut.Pieces["idea"]);
        Assert.Equal("A hunch.", cut.Pieces["quarantine"]);
        Assert.Empty(cut.Missing);
        Assert.Equal(["LEAK CHECK"], cut.Unrouted);
    }

    // The idea must not become the end of the problem because the model wrote its heading another way.
    [Theory]
    [InlineData("## IDEA")]
    [InlineData("# Idea:")]
    [InlineData("###### idea")]
    [InlineData("**IDEA**")]
    [InlineData("**Idea**:")]
    [InlineData("### **IDEA** (three points)")]
    public void ADeclaredNameStartsItsSectionHoweverItIsWritten(string heading)
    {
        CutOutput cut = OutputCutter.Cut(member, $"### PROBLEM\nThe need.\n{heading}\nThe secret.");

        Assert.Equal("The need.", cut.Pieces["problem"]);
        Assert.Equal("The secret.", cut.Pieces["idea"]);
    }

    [Fact]
    public void AnUndeclaredHeadingAtTheFormatsLevelGoesToNobody()
    {
        CutOutput cut = OutputCutter.Cut(member, "### PROBLEM\nThe need.\n#### A detail\nKept.\n### SOLUTION\nThe secret.\n### IDEA\n1. x");

        Assert.Equal("The need.\n#### A detail\nKept.", cut.Pieces["problem"]);
        Assert.Equal(["SOLUTION"], cut.Unrouted);
        Assert.DoesNotContain(cut.Pieces.Values, piece => piece.Contains("The secret.", StringComparison.Ordinal));
    }

    [Fact]
    public void AHeadingInsideACodeBlockIsText()
    {
        CutOutput cut = OutputCutter.Cut(member, "### PROBLEM\n```md\n### IDEA\nquoted\n```\nEnd.\n### IDEA\n1. x");

        Assert.Equal("```md\n### IDEA\nquoted\n```\nEnd.", cut.Pieces["problem"]);
        Assert.Equal("1. x", cut.Pieces["idea"]);
    }

    [Theory]
    [InlineData("### PROBLEM\na\n### IDEA\nb\n### PROBLEM\nc", "wrote the section PROBLEM twice")]
    [InlineData("### PROBLEM\n```\nopen\n### IDEA\nb", "left a code block open")]
    [InlineData("### PROBLEM\n```\nopen\n```json\n### IDEA\nb", "left a code block open")]
    public void AnAnswerThatCannotBeCutForSureIsRefused(string answer, string reason) =>
        Assert.Contains(reason, Assert.Throws<MetaconcertException>(() => OutputCutter.Cut(member, answer)).Message, StringComparison.Ordinal);

    [Fact]
    public void APieceNobodyWroteIsReportedMissing() =>
        Assert.Equal(["idea", "quarantine"], OutputCutter.Cut(member, "### PROBLEM\nx").Missing);

    [Fact]
    public void AMemberWithOnePieceGivesItsWholeAnswer()
    {
        CutOutput cut = OutputCutter.Cut(TestMembers.Parse(), "Before.\n### FINDINGS\nOne.\n### MORE\nTwo.\n");

        Assert.Equal("Before.\n### FINDINGS\nOne.\n### MORE\nTwo.", cut.Pieces["findings"]);
        Assert.Equal(["findings"], OutputCutter.Cut(TestMembers.Parse(), "  \n").Missing);
    }

    [Fact]
    public void ThePiecesOfSeveralSectionsKeepTheirHeadings()
    {
        MemberFile observer = MemberLibrary.Embedded().Members["mc-observer"];

        CutOutput cut = OutputCutter.Cut(observer, "### OBSERVED\n- 500\n\n### QUARANTINED (withheld from all downstream members)\n**A. Reporter's own instinct**\nthe cache\n\n### MISSING\n- logs");

        Assert.Equal("### OBSERVED\n- 500\n\n### MISSING\n- logs", cut.Pieces["symptom-brief"]);
        Assert.Equal("**A. Reporter's own instinct**\nthe cache", cut.Pieces["quarantine"]);
    }
}
