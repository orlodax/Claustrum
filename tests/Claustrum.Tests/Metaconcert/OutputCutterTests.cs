using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert;

public sealed class OutputCutterTests
{
    private const string Secret = "The secret.";

    private readonly MemberFile member = TestMembers.Splitting();
    private readonly MemberFile dividing = TestMembers.Dividing();
    private readonly MemberFile observer = MemberLibrary.Embedded().Members["mc-observer"];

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
    [InlineData("###IDEA")]
    [InlineData("###\u00A0IDEA")]
    [InlineData("\uFEFF### IDEA")]
    [InlineData("### 4. IDEA")]
    [InlineData("### \U0001F4A1 IDEA")]
    [InlineData("**IDEA**")]
    [InlineData("**Idea**:")]
    [InlineData("**IDEA** (inferred)")]
    [InlineData("**IDEA**.")]
    [InlineData("**4. IDEA**")]
    [InlineData("4. **IDEA**")]
    [InlineData("***IDEA***")]
    [InlineData("__IDEA__")]
    [InlineData("<h3>IDEA</h3>")]
    [InlineData("### **IDEA** (three points)")]
    [InlineData("### IDEA [inferred]")]
    public void ADeclaredNameStartsItsSectionHoweverItIsWritten(string heading)
    {
        CutOutput cut = OutputCutter.Cut(dividing, $"### PROBLEM\nThe need.\n{heading}\n{Secret}\n### REASONS\nR1.");

        Assert.Equal("The need.", cut.Pieces["problem"]);
        Assert.Equal(Secret, cut.Pieces["idea"]);
        Assert.Equal("R1.", cut.Pieces["reasons"]);
    }

    // These may be the section or may not: nobody gets the text, and nobody guesses.
    [Theory]
    [InlineData("**IDEA:** 1. ")]
    [InlineData("IDEA: 1. ")]
    [InlineData("IDEA - ")]
    [InlineData("IDEA\n----\n")]
    [InlineData("IDEA:\n")]
    [InlineData("- **IDEA**\n")]
    [InlineData("> ### IDEA\n")]
    [InlineData("    ### IDEA\n")]
    [InlineData("- **Idea**: ")]
    [InlineData("### THE PROPOSAL\n")]
    [InlineData("##THE PROPOSAL\n")]
    public void ALineThatOnlyLooksLikeASectionSendsItsTextToNobody(string opening)
    {
        CutOutput cut = OutputCutter.Cut(dividing, $"### PROBLEM\nThe need.\n{opening}{Secret}\n### IDEA\nI1.");

        Assert.Equal("The need.", cut.Pieces["problem"]);
        Assert.Equal("I1.", cut.Pieces["idea"]);
        Assert.Single(cut.Unrouted);
    }

    [Theory]
    [InlineData("Idea: a word for what one has in mind.")]
    [InlineData("Ideas are welcome.")]
    [InlineData("- Reasons for leaving were not given.")]
    [InlineData("#42 is still open.")]
    [InlineData("**Problem 1**: the hours.")]
    [InlineData("#### A detail")]
    [InlineData("- **Reasons given** were three.")]
    [InlineData("**Idea generation** is slow.")]
    [InlineData("# systemctl status api")]
    public void ALineOfProseStaysWhereItIs(string line) =>
        Assert.Equal($"The need.\n{line}\nMore.", OutputCutter.Cut(dividing, $"### PROBLEM\nThe need.\n{line}\nMore.\n### IDEA\nI1.").Pieces["problem"]);

    [Fact]
    public void ASectionAlreadyWrittenCanBeTalkedAbout() =>
        Assert.Equal(
            "- PROBLEM: no\n- **IDEA:** yes\nREASONS: no",
            OutputCutter.Cut(dividing, "### PROBLEM\na\n### IDEA\nb\n### REASONS\nc\n### CHANGED\n- PROBLEM: no\n- **IDEA:** yes\nREASONS: no").Pieces["changed"]);

    [Theory]
    [InlineData("**PROBLEM**\nno\n**IDEA** (yes)")]
    [InlineData("#### PROBLEM\nno")]
    public void ItsNameOnALineOfItsOwnIsTalkToo(string talk) =>
        Assert.Equal(talk, OutputCutter.Cut(dividing, $"### PROBLEM\na\n### IDEA\nb\n### REASONS\nc\n### CHANGED\n{talk}").Pieces["changed"]);

    [Theory]
    [InlineData("### IDEA: none stated", "none stated")]
    [InlineData("### **IDEA** - a locker", "a locker")]
    public void WhatAHeadingSaysAfterItsNameIsTheSectionsFirstLine(string heading, string piece) =>
        Assert.Equal(piece, OutputCutter.Cut(dividing, $"### PROBLEM\na\n{heading}\n### REASONS\nc").Pieces["idea"]);

    // The piece is shorter than what the member wrote, and nothing else would say so.
    [Fact]
    public void APieceThatLostItsEndIsNamed()
    {
        Assert.Equal(["problem"], OutputCutter.Cut(dividing, "### PROBLEM\na\n- **Idea**: b\nc\n### IDEA\nd").CutShort);
        Assert.Empty(OutputCutter.Cut(dividing, "### PROBLEM\na\n### A note\nb\n### IDEA\nd").CutShort);
    }

    // In the held section only the format's next heading ends it: what it holds goes to nobody already, and must all be there to compare with.
    [Fact]
    public void AHeldSectionKeepsItsOwnHeadings()
    {
        const string Held = "### A. Reporter's own instinct\n- **Missing index** on orders\n**Environment:** the proxy\n**OBSERVED**\n- it was the proxy";

        CutOutput cut = OutputCutter.Cut(observer, $"### OBSERVED\n- 500\n### QUARANTINED\n{Held}\n### MISSING\n- logs");

        Assert.Equal(Held, cut.Pieces["quarantine"]);
        Assert.Equal("### OBSERVED\n- 500\n\n### MISSING\n- logs", cut.Pieces["symptom-brief"]);
    }

    // Every spelling of the held section, in the member whose neighbours go straight to the next reader.
    [Theory]
    [InlineData("**QUARANTINED** (withheld from all downstream members)\n")]
    [InlineData("###QUARANTINED\n")]
    [InlineData("**QUARANTINED:** ")]
    [InlineData("QUARANTINED:\n")]
    [InlineData("- **Quarantined**\n")]
    [InlineData("#### What the reporter believes\n")]
    [InlineData("What the reporter believes:\n")]
    public void AHeldPassageIsNeverInTheBrief(string opening)
    {
        string answer = $"### OBSERVED\n- 500\n\n### CONSTRAINTS\n- none\n\n{opening}{Secret}\n\n### MISSING\n- logs";
        CutOutput? cut = null;
        MetaconcertException? refusal = null;
        try
        {
            cut = OutputCutter.Cut(observer, answer);
        }
        catch (MetaconcertException stopped)
        {
            refusal = stopped;
        }

        Assert.True(refusal is not null || cut?.Pieces["quarantine"] == Secret, "neither refused nor set apart");
        Assert.DoesNotContain(Secret, cut?.Pieces["symptom-brief"] ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void AHeldSectionWrittenOnceIsNotTalkedAboutAfterwards()
    {
        CutOutput cut = OutputCutter.Cut(observer, $"### OBSERVED\n- 500\n### QUARANTINED\nThe cache.\n### MISSING\n- logs\n**QUARANTINED:** {Secret}");

        Assert.Equal("### OBSERVED\n- 500\n\n### MISSING\n- logs", cut.Pieces["symptom-brief"]);
        Assert.Equal("The cache.", cut.Pieces["quarantine"]);
    }

    [Theory]
    [InlineData("```npm start``` fails at night.\n```json\n{}\n```")]
    [InlineData("- ```sh\n  a\n  ```\n- ```sh\n  b\n  ```")]
    [InlineData("> ```\n> quoted\n> ```")]
    [InlineData("~~~\n```\n~~~")]
    [InlineData("````md\n```\n### Elsewhere\n````")]
    [InlineData("```sh\n# install\n```")]
    public void ACodeBlockDoesNotHideTheNextSection(string block)
    {
        CutOutput cut = OutputCutter.Cut(dividing, $"### PROBLEM\n{block}\n### IDEA\n{Secret}\n### REASONS\nR1.");

        Assert.Equal(block, cut.Pieces["problem"]);
        Assert.Equal(Secret, cut.Pieces["idea"]);
    }

    [Theory]
    [InlineData("### PROBLEM\na\n### IDEA\nb\n### PROBLEM\nc", "wrote the section PROBLEM twice")]
    [InlineData("### PROBLEM\n```\nopen\n", "left a code block open")]
    [InlineData("### PROBLEM\n```\nopen\n### IDEA\nb\n```", "wrote the heading IDEA inside a code block")]
    [InlineData("### PROBLEM\na\n#### The proposal\nb\n### REASONS\nc", "wrote PROBLEM and no section IDEA")]
    [InlineData("### PROBLEM\na\n#### The proposal\nb\n### OTHER IDEAS\nnone", "wrote PROBLEM and no section IDEA")]
    public void AnAnswerThatCannotBeCutForSureIsRefused(string answer, string reason) =>
        Assert.Contains(reason, Assert.Throws<MetaconcertException>(() => OutputCutter.Cut(dividing, answer)).Message, StringComparison.Ordinal);

    // The splitter stops after IDEA when there is none, and writes CHANGED only for a second split.
    [Theory]
    [InlineData("", "reasons, changed")]
    [InlineData("\n### CHANGED\nPROBLEM: no", "reasons")]
    public void WhatIsMissingWhereNothingCanHideIsReportedAndTheRestIsGood(string end, string missing)
    {
        CutOutput cut = OutputCutter.Cut(dividing, $"### PROBLEM\nx\ny\n### IDEA\nNO IDEA{end}");

        Assert.Equal(missing, string.Join(", ", cut.Missing));
        Assert.Equal("NO IDEA", cut.Pieces["idea"]);
    }

    [Theory]
    [InlineData("### OBSERVED\n- a\n- b\n### MISSING\n- c")]
    [InlineData("### OBSERVED\n- a\n- b\n### QUARANTINED\n\n### MISSING\n- c")]
    public void AMissingOrEmptyHeldSectionSpoilsTheWholeAnswer(string answer) =>
        Assert.Contains("wrote OBSERVED and no section QUARANTINED", Assert.Throws<MetaconcertException>(() => OutputCutter.Cut(observer, answer)).Message, StringComparison.Ordinal);

    // A hunch under a bold "Environment" would join the brief, whose own ENVIRONMENT the member forgot.
    [Fact]
    public void GoingBackToAnEarlierSectionInsideAHeldOneIsRefused() =>
        Assert.Contains(
            "went back to ENVIRONMENT inside QUARANTINED",
            Assert.Throws<MetaconcertException>(() => OutputCutter.Cut(observer, $"### OBSERVED\n- 500\n### QUARANTINED\nx\n**Environment**\n{Secret}\n### MISSING\n- logs")).Message,
            StringComparison.Ordinal);

    // Step 5 of the observer's own procedure: nothing observed, say so and stop.
    [Fact]
    public void AnObserverWithNothingToSetApartMayStop() =>
        Assert.Equal(["quarantine"], OutputCutter.Cut(observer, "### OBSERVED\nThe report holds no reproducible observation.").Missing);

    [Fact]
    public void AMemberWithOnePieceGivesItsWholeAnswer()
    {
        CutOutput cut = OutputCutter.Cut(TestMembers.Parse(), "Before.\n### FINDINGS\nOne.\n### MORE\nTwo.\n");

        Assert.Equal("Before.\n### FINDINGS\nOne.\n### MORE\nTwo.", cut.Pieces["findings"]);
        Assert.Equal(["findings"], OutputCutter.Cut(TestMembers.Parse(), "  \n").Missing);
    }

    [Fact]
    public void AMemberWithOnePieceAndASectionsLineGivesOnlyThose()
    {
        MemberFile one = TestMembers.Parse(sections: "findings = FINDINGS", output: "### FINDINGS\nx\n\n### PRIVATE\nx");

        Assert.Equal("One.", OutputCutter.Cut(one, $"### FINDINGS\nOne.\n### PRIVATE\n{Secret}").Pieces["findings"]);
    }

    [Fact]
    public void ThePiecesOfSeveralSectionsKeepTheirHeadings()
    {
        CutOutput cut = OutputCutter.Cut(observer, "### OBSERVED\n- 500\n- **Environment**: said to be production\n\n### QUARANTINED (withheld from all downstream members)\n**A. Reporter's own instinct**\nthe cache\n\n### MISSING\n- logs");

        Assert.Equal("### OBSERVED\n- 500\n- **Environment**: said to be production\n\n### MISSING\n- logs", cut.Pieces["symptom-brief"]);
        Assert.Equal("**A. Reporter's own instinct**\nthe cache", cut.Pieces["quarantine"]);
    }

    // A hundred thousand characters that almost match: the answer is a model's, and a run must not hang on it.
    [Theory]
    [InlineData("- ")]
    [InlineData("<")]
    [InlineData("1. ")]
    [InlineData("*")]
    [InlineData("> ")]
    public void ALineBuiltToBacktrackIsReadAtOnce(string part)
    {
        string line = string.Concat(Enumerable.Repeat(part, 100_000 / part.Length)) + "x";
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        OutputCutter.Cut(dividing, $"### PROBLEM\n{line}\n### IDEA\nI1.");

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }
}
