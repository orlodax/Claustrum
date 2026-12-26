using System.Text.RegularExpressions;
using Claustrum.Core.IO;
using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

/// <summary>
/// The material under examination, checked before anybody is paid to read it. <see cref="Text"/> is null for a PDF, which the members open
/// themselves. <see cref="Name"/> titles a map nobody could name better.
/// </summary>
internal sealed partial record SourceText(string Path, string Name, string? Text)
{
    // Measured 2026-12-26 on sealed runs: a text of 389,000 characters is read whole, last line included, and so is one line of 13,000. What
    // limits a member is its context, and a text that does not fit is read in part without anybody saying which part.
    private const int LongestText = 400_000;

    private static ReadOnlySpan<byte> PdfMark => "%PDF-"u8;

    public bool IsConversation => Text is not null && Turn().IsMatch(Text);

    public static SourceText Open(IPlatform platform, string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        string name = System.IO.Path.GetFileNameWithoutExtension(full);
        if (Directory.Exists(full))
            throw new MetaconcertException($"{path} is a folder: name the file to examine");
        if (!File.Exists(full))
            throw new MetaconcertException($"no such file: {path}");

        string text = platform.ReadRegularFileText(full, out string? refusal) ?? "";
        if (IsPdf(full, text))
            return new SourceText(full, name, Text: null);
        if (refusal is not null)
            throw new MetaconcertException($"{path}: {refusal}");
        if (text.Contains('\0'))
            throw new MetaconcertException($"{path} is neither text nor a PDF: convert it to text first");
        if (string.IsNullOrWhiteSpace(text))
            throw new MetaconcertException($"{path} is empty");

        return text.Length <= LongestText
            ? new SourceText(full, name, text)
            : throw new MetaconcertException($"{path} is too long to be read whole ({text.Length:N0} characters, at most {LongestText:N0}): give the part to examine as a file of its own");
    }

    private static bool IsPdf(string path, string text)
    {
        if (text.Length > 0)
            return text.StartsWith("%PDF-", StringComparison.Ordinal);
        if (!System.IO.Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return false;

        // Over the size a text may have: the first bytes are enough.
        using FileStream? stream = PlainFile.OpenRead(path, out _);
        byte[] start = new byte[PdfMark.Length];
        return stream is not null && stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && PdfMark.SequenceEqual(start);
    }

    // The marks Metaconcert's conversation.py puts before each turn.
    [GeneratedRegex(@"^\[\[U[0-9]+\]\]", RegexOptions.Multiline)]
    private static partial Regex Turn();
}
