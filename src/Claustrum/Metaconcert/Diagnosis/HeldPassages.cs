using System.Security.Cryptography;
using System.Text;

namespace Claustrum.Metaconcert;

// The name of one leave the person gave: these words, of this piece, in that one. Kept in place of the words.
internal static class HeldPassages
{
    public static string Hash(HeldPassage passage)
    {
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', new[] { passage.Withheld, passage.SentIn }.Concat(passage.Passages)))));
    }
}
