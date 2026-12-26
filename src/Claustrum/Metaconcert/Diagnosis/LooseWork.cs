namespace Claustrum.Metaconcert;

/// <summary>What only the copy holds: files that differ from its commit, and a commit no branch reaches.</summary>
internal sealed record LooseWork(int Files, string? Commit)
{
    public bool Nothing => Files == 0 && Commit is null;

    public override string ToString()
    {
        string files = Files == 0 ? "" : $"{Files} {(Files == 1 ? "file" : "files")} changed and not committed";
        string commit = Commit is null ? "" : $"commit {Commit[..Math.Min(12, Commit.Length)]}, on no branch";
        return string.Join(" and ", new[] { files, commit }.Where(part => part.Length > 0));
    }
}
