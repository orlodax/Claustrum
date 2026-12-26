using System.Security.Cryptography;
using System.Text;

namespace Claustrum.Metaconcert;

// The only place a member's message is made. It walks the member's own `receives`, so what a member is not declared to receive has no way in,
// and it writes nothing but the pieces and the names around them: there is no parameter for a sentence of the caller's.
internal static class MessageComposer
{
    // mayBeAbsent: the names this run can do without. Any other the member receives and the run lacks is an error, never a message with a hole.
    public static ComposedMessage Compose(MemberFile member, PieceStore pieces, string room, string[] mayBeAbsent)
    {
        StringBuilder text = new();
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
                Append(name, piece);
                sent.Add(Described(name, Encoding.UTF8.GetBytes(piece)));
                sentTexts[name] = piece;
            }
            else if (pieces.FindFile(name) is { } file)
            {
                string place = Path.Combine(room, Path.GetFileName(file));
                Append(name, place);
                sent.Add(Described(name, File.ReadAllBytes(file)));
                files[file] = place;
            }
            else
                absent.Add(name);
        }

        string[] missing = [.. absent.Except(mayBeAbsent, StringComparer.Ordinal)];
        return missing.Length == 0
            ? new ComposedMessage(text.ToString(), [.. sent], files, [.. absent], Copies(member, pieces, sentTexts))
            : throw new MetaconcertException($"{member.Name} needs {string.Join(", ", missing)}, which this run does not have");

        void Append(string name, string content) => text.Append('<').Append(name).Append(">\n").Append(content).Append("\n</").Append(name).Append(">\n\n");
    }

    // Against every held piece and every text the member's `never` names. A withheld file (the source) is not compared: the pieces are cut from
    // it, so each of them would match.
    private static CopiedPassage[] Copies(MemberFile member, PieceStore pieces, Dictionary<string, string> sent)
    {
        Dictionary<string, string> withheld = pieces.Held();
        foreach (string name in member.Never)
            if (!withheld.ContainsKey(name) && pieces.Find(name) is { } text)
                withheld[name] = text;

        return [.. withheld
            .SelectMany(hidden => sent.Select(piece => CopyCheck.Find(hidden.Key, hidden.Value, piece.Key, piece.Value)))
            .OfType<CopiedPassage>()];
    }

    private static SentPiece Described(string name, byte[] content) => new(name, content.LongLength, Convert.ToHexStringLower(SHA256.HashData(content)));
}
