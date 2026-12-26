using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The pieces of one run, as files. A held one lands in its own folder by its name alone, and Find does not look there: whoever composes a
// message has no way to ask for it. Only Held returns those, for the person, the ledger and the check on the way out.
internal sealed partial class PieceStore(string folder)
{
    private readonly string routable = Path.Combine(folder, "pieces");
    private readonly string held = Path.Combine(folder, "held");
    private readonly string files = Path.Combine(folder, "files");

    public void Keep(string name, string text)
    {
        string home = HeldPieces.Contains(Checked(name)) ? held : routable;
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, $"{name}.md"), text);
    }

    /// <summary>
    /// A piece that is a whole file, copied under the piece's own name: the original's name can say what the text proposes.
    /// </summary>
    public void KeepFile(string name, string path)
    {
        if (HeldPieces.Contains(Checked(name)))
            throw new MetaconcertException($"{name} goes to no member, so it cannot be a file one reads");

        Directory.CreateDirectory(files);
        if (FindFile(name) is { } earlier)
            File.Delete(earlier);
        File.Copy(path, Path.Combine(files, name + Path.GetExtension(path)), overwrite: true);
    }

    public string? Find(string name) => Read(routable, Checked(name));

    public string? FindFile(string name) =>
        Directory.Exists(files) ? Directory.EnumerateFiles(files, $"{Checked(name)}.*").Append(Path.Combine(files, name)).FirstOrDefault(File.Exists) : null;

    public Dictionary<string, string> Held() => Directory.Exists(held)
        ? Directory.EnumerateFiles(held, "*.md").ToDictionary(path => Path.GetFileNameWithoutExtension(path), File.ReadAllText, StringComparer.Ordinal)
        : [];

    private static string? Read(string home, string name) => Path.Combine(home, $"{name}.md") is { } path && File.Exists(path) ? File.ReadAllText(path) : null;

    // The names come from member files, and one of them becomes a path.
    private static string Checked(string name) =>
        PieceName().IsMatch(name) ? name : throw new MetaconcertException($"'{name}' is not a piece name (lower-case letters, digits and hyphens)");

    [GeneratedRegex(@"^[a-z][a-z0-9-]*\z")]
    private static partial Regex PieceName();
}
