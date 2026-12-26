using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert;

internal static class TestMembers
{
    /// <summary>A member file with the given contract; every other line is a valid default.</summary>
    public static string Text(
        string receives = "problem", string never = "idea", string produces = "findings", string tools = "Read", string? sections = null, string output = "### FINDINGS\nText.") => $"""
        ---
        name: mc-test
        description: A member for tests.
        tools: {tools}
        model: sonnet
        ---

        ## MEMBRANE

            phase:     read
            domain:    reasoning
            receives:  {receives}
            never:     {never}
            produces:  {produces}
        {(sections is null ? "" : $"    sections:  {sections}\n")}
        You test things.

        {output}
        """;

    public static MemberFile Parse(
        string receives = "problem", string never = "idea", string produces = "findings", string tools = "Read", string? sections = null, string output = "### FINDINGS\nText.") =>
        MemberFileParser.Parse(Text(receives, never, produces, tools, sections, output), "mc-test.md");

    /// <summary>A member that writes four pieces in this order, the last only sometimes, and one section that is no piece.</summary>
    public static MemberFile Dividing() => Parse(
        receives: "source", never: "findings", produces: "problem, idea, reasons, changed",
        output: "### PROBLEM\nx\n\n### IDEA\nx\n\n### OTHER IDEAS\nx\n\n### REASONS\nx\n\n### CHANGED\nx");

    /// <summary>A member that writes three pieces, one of them held, and one section that is no piece.</summary>
    public static MemberFile Splitting() => Parse(
        receives: "source", never: "findings", produces: "problem, idea, quarantine", output: "### PROBLEM\nx\n\n### IDEA\nx\n\n### QUARANTINE (withheld)\nx\n\n### LEAK CHECK\nx");
}
