namespace Claustrum.Metaconcert;

/// <summary>What only the copy holds: files that differ from its commit, and a commit no branch reaches.</summary>
internal sealed record LooseWork(int Files, string? Commit, string[]? Names = null)
{
    private const int Shown = 5;

    public static readonly LooseWork None = new(0, null);

    public bool Nothing => Files == 0 && Commit is null;

    /// <summary>The first few of <paramref name="names"/>, and how many more there are.</summary>
    public static string Few(string[] names)
    {
        return $"{string.Join(", ", names.Take(Shown))}{(names.Length > Shown ? $" and {names.Length - Shown} more" : "")}";
    }

    public override string ToString()
    {
        string named = Names is [_, ..] ? $" ({Few(Names)})" : "";
        string files = Files == 0 ? "" : $"{Files} {(Files == 1 ? "file" : "files")} changed and not committed{named}";
        string commit = Commit is null ? "" : $"commit {Commit[..Math.Min(12, Commit.Length)]}, on no branch";
        return string.Join(" and ", new[] { files, commit }.Where(part => part.Length > 0));
    }
}
