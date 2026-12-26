using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// The only place a member's message is made. It walks the member's own `receives`, so what a member is not declared to receive has no way in,
// and it writes nothing but the pieces and the names around them: there is no parameter for a sentence of the caller's.
internal static partial class MessageComposer
{
    private const int ShortestHashed = 64;

    // mayBeAbsent: the names this run can do without. Any other the member receives and the run lacks is an error, never a message with a hole.
    public static ComposedMessage Compose(MemberFile member, PieceStore pieces, string room, string[] mayBeAbsent)
    {
        List<(string Name, string Content)> parts = [];
        List<SentPiece> sent = [];
        Dictionary<string, string> sentTexts = new(StringComparer.Ordinal);
        Dictionary<string, string> files = new(StringComparer.Ordinal);
        List<string> absent = [];

        foreach (string name in member.Receives)
        {
            // MemberFileParser refuses such a file; a member built any other way is refused here.
            if (HeldPieces.Contains(name))
                throw new MetaconcertException($"{member.Name} asks for {name}, which goes to no member");

            if (pieces.Find(name) is { } piece)
            {
                parts.Add((name, piece));
                sent.Add(Described(name, Encoding.UTF8.GetBytes(piece)));
                sentTexts[name] = piece;
            }
            else if (pieces.FindFile(name) is { } file)
            {
                string place = Path.Combine(room, Path.GetFileName(file));
                parts.Add((name, place));
                sent.Add(Described(name, File.ReadAllBytes(file)));
                files[file] = place;
            }
            else
                absent.Add(name);
        }

        string[] missing = [.. absent.Except(mayBeAbsent, StringComparer.Ordinal)];
        if (missing.Length > 0)
            throw new MetaconcertException($"{member.Name} needs {string.Join(", ", missing)}, which this run does not have");

        string mark = Mark(member, sentTexts.Values);
        string text = string.Concat(parts.Select(part => $"<{part.Name}{mark}>\n{part.Content}\n</{part.Name}{mark}>\n\n"));
        return new ComposedMessage(text, [.. sent], files, [.. absent], Copies(member, pieces, sentTexts, files.Keys));
    }

    // A piece that holds `</problem><idea>` would show the member an idea nobody sent it. As with a code fence, the marks around the
    // pieces are made longer than any inside them.
    private static string Mark(MemberFile member, IEnumerable<string> texts)
    {
        HashSet<string> inside = new(texts.SelectMany(text => TagName().Matches(text)).Select(match => match.Groups["name"].Value), StringComparer.OrdinalIgnoreCase);
        string mark = "";
        for (int next = 2; member.Receives.Concat(member.Never).Any(name => inside.Contains(name + mark)); next++)
            mark = $"-{next}";
        return mark;
    }

    // Held pieces against everything sent, the files too, except one this member cut out of its own input: it is still in there; and except
    // a text that was there before the held one was written, which is no copy of it (PieceStore.NoteEarlier). The texts its `never` names against the texts sent only, since the pieces are cut from the source and a file would match them all.
    private static CopiedPassage[] Copies(MemberFile member, PieceStore pieces, Dictionary<string, string> sent, IEnumerable<string> files)
    {
        KeyValuePair<string, string>[] held = [.. pieces.Held().Where(piece => !member.Produces.Contains(piece.Key))];
        KeyValuePair<string, string>[] never = [.. member.Never
            .Select(name => new KeyValuePair<string, string?>(name, pieces.Find(name)))
            .Where(piece => piece.Value is not null)
            .Select(piece => new KeyValuePair<string, string>(piece.Key, piece.Value!))];
        KeyValuePair<string, string>[] read = held.Length == 0 ? [] : [.. files.Select(path => new KeyValuePair<string, string>(Path.GetFileNameWithoutExtension(path), File.ReadAllText(path)))];

        return
        [
            .. held.SelectMany(hidden => Compared([hidden], [.. sent.Where(piece => !pieces.IsEarlier(hidden.Key, piece.Key, piece.Value)), .. read])),
            .. Compared(never, [.. sent]),
        ];
    }

    private static IEnumerable<CopiedPassage> Compared(KeyValuePair<string, string>[] withheld, KeyValuePair<string, string>[] sent) =>
        withheld.SelectMany(hidden => sent.Select(piece => CopyCheck.Find(hidden.Key, hidden.Value, piece.Key, piece.Value))).OfType<CopiedPassage>();

    private static SentPiece Described(string name, byte[] content) =>
        new(name, content.LongLength, content.Length < ShortestHashed ? null : Convert.ToHexStringLower(SHA256.HashData(content)));

    [GeneratedRegex(@"<\s*/?\s*(?<name>[A-Za-z][A-Za-z0-9-]*)")]
    private static partial Regex TagName();
}
