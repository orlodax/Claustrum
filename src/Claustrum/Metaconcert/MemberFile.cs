namespace Claustrum.Metaconcert;

/// <summary>
/// One <c>mc-*.md</c> file: its system prompt and the contract in its <c>## MEMBRANE</c> block. <see cref="Headings"/> are the section names its
/// output format declares, in <see cref="SectionName"/> form and in its order; <see cref="Sections"/> says which of them make which piece, and
/// is empty when the one piece is the whole answer.
/// </summary>
public sealed record MemberFile(
    string Name,
    string SystemPrompt,
    string Model,
    string[] Tools,
    string Phase,
    string Domain,
    string[] Receives,
    string[] Never,
    string[] Produces,
    string[] Headings,
    Dictionary<string, string[]> Sections)
{
    public bool RunsCommands => Tools.Contains("Bash");

    public bool Edits => Tools.Contains("Edit") || Tools.Contains("Write");
}
