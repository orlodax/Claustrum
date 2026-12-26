namespace Claustrum.Core.Model;

/// <summary>
/// A role that starts with its own system prompt, its brief and nothing else: no instruction file of the user's or the repo's, no memory,
/// no git status, no plugin, no MCP server, and exactly <paramref name="Tools"/>, whose file tools stay inside the run's working directory.
/// A backend opts in with <c>IBackend.CanSeal</c>; any other refuses the run. What a seal does not cover: NOTES.md "A sealed start".
/// </summary>
/// <param name="Tools">The tools the run is offered, by the harness's own names; empty for a role that only reads its brief.</param>
public sealed record SealedStart(string[] Tools)
{
    /// <summary>Files its file tools must not open, find or search even inside the working directory, as absolute paths. A shell is not stopped by this.</summary>
    public string[] ClosedFiles { get; init; } = [];
}
