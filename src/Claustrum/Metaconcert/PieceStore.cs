using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Claustrum.Core.IO;

namespace Claustrum.Metaconcert;

// The pieces of one run, as files. A held one lands in its own folder by its name alone, and Find does not look there: whoever composes a
// message has no way to ask for it. Only Held returns those, for the person, the ledger and the check on the way out.
// Members run side by side in one folder, so every reading and writing takes the gate.
internal sealed partial class PieceStore(string folder)
{
    private readonly string routable = Path.Combine(folder, "pieces");
    private readonly string held = Path.Combine(folder, "held");
    private readonly string files = Path.Combine(folder, "files");
    private readonly Lock gate = new();

    /// <summary>Several readings as one: no member's answer is filed in the middle of them.</summary>
    public T Together<T>(Func<T> readings)
    {
        lock (gate)
            return readings();
    }

    public void Keep(string name, string text)
    {
        lock (gate)
        {
            Drop(name);
            string home = HomeOf(name);
            Directory.CreateDirectory(home);
            AtomicFile.WriteAllText(Path.Combine(home, $"{name}.md"), text);
        }
    }

    /// <summary>
    /// What a member's run leaves of the pieces it produces: these and no other. One it did not write this time is gone, so nobody is
    /// handed half of one answer and half of an earlier one.
    /// </summary>
    public void Replace(string[] produced, Dictionary<string, string> pieces)
    {
        lock (gate)
        {
            foreach (string name in produced)
                Drop(name);
            foreach ((string name, string text) in pieces)
                Keep(name, text);
        }
    }

    /// <summary>
    /// A piece that is a whole file, copied under the piece's own name: the original's name can say what the text proposes.
    /// <paramref name="kind"/> is the extension it must have, when what it is does not depend on what it was called.
    /// </summary>
    public void KeepFile(string name, string path, string? kind = null)
    {
        RefuseHeldFile(name);
        lock (gate)
        {
            // Everything after the last dot of `collected. Rossi sells the shop` is no extension, and would go out with the path.
            string extension = kind ?? (Path.GetExtension(path) is { } found && Extension().IsMatch(found) ? found : "");
            Drop(name);
            Directory.CreateDirectory(files);
            File.Copy(path, Path.Combine(files, name + extension), overwrite: true);
        }
    }

    /// <summary>A text a member is to read as a file: what is long, or is material to examine and not a part of its message.</summary>
    public void KeepAsFile(string name, string text)
    {
        lock (gate)
        {
            RefuseHeldFile(name);
            Drop(name);
            Directory.CreateDirectory(files);
            AtomicFile.WriteAllText(Path.Combine(files, $"{name}.md"), text);
        }
    }

    public string? Find(string name)
    {
        string path = Path.Combine(routable, $"{PieceName.Checked(name)}.md");
        lock (gate)
            return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string? FindFile(string name)
    {
        PieceName.Checked(name);
        lock (gate)
            return Directory.Exists(files)
                ? Directory.EnumerateFiles(files).FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == name)
                : null;
    }

    public Dictionary<string, string> Held()
    {
        lock (gate)
            return Directory.Exists(held)
                ? Directory.EnumerateFiles(held, "*.md").ToDictionary(path => Path.GetFileNameWithoutExtension(path), File.ReadAllText, StringComparer.Ordinal)
                : [];
    }

    /// <summary>
    /// Notes every text that is here before the author of a held piece starts, but those it writes itself: what both say, the held one
    /// took from them. Only for a piece its author writes anew, never for one cut out of what was already there.
    /// </summary>
    public void NoteEarlier(string heldName, string[] itsAuthorWrites)
    {
        lock (gate)
        {
            string[] here = Directory.Exists(routable) ? Directory.GetFiles(routable, "*.md") : [];
            Directory.CreateDirectory(held);
            AtomicFile.WriteAllText(
                NoteFor(heldName),
                string.Join('\n', here.Where(path => !itsAuthorWrites.Contains(Path.GetFileNameWithoutExtension(path))).Select(path => Print(Path.GetFileNameWithoutExtension(path), File.ReadAllText(path)))));
        }
    }

    /// <summary>Whether this very text was here, under this name, when <see cref="NoteEarlier"/> looked.</summary>
    public bool IsEarlier(string heldName, string name, string text)
    {
        lock (gate)
            return File.Exists(NoteFor(heldName)) && File.ReadAllLines(NoteFor(heldName)).Contains(Print(name, text));
    }

    private string NoteFor(string heldName) => Path.Combine(held, $"{PieceName.Checked(heldName)}.earlier");

    private static string Print(string name, string text) => $"{name} {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}";

    // A name is one thing at a time: the text filed last or the file kept last.
    private void Drop(string name)
    {
        string text = Path.Combine(HomeOf(name), $"{name}.md");
        if (File.Exists(text))
            File.Delete(text);
        if (FindFile(name) is { } file)
            File.Delete(file);
    }

    private static void RefuseHeldFile(string name)
    {
        if (HeldPieces.Contains(PieceName.Checked(name)))
            throw new MetaconcertException($"{name} goes to no member, so it cannot be a file one reads");
    }

    private string HomeOf(string name) => HeldPieces.Contains(PieceName.Checked(name)) ? held : routable;

    [GeneratedRegex(@"^\.[A-Za-z0-9]{1,5}\z")]
    private static partial Regex Extension();
}
