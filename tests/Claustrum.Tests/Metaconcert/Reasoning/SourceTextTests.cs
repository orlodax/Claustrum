using System.Text;
using Claustrum.Core.Platform;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Reasoning;

public sealed class SourceTextTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("claustrum-source-").FullName;

    public void Dispose() => TempTree.Delete(folder);

    private SourceText Open(string name, byte[] content)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, content);
        return SourceText.Open(new RealPlatform(), path);
    }

    [Fact]
    public void ATextIsReadAndAConversationIsRecognised()
    {
        Assert.False(Open("plan.md", "A plan about [[U1]] marks."u8.ToArray()).IsConversation);
        Assert.True(Open("talk.md", "[[U1]]\nHello\n\n[[A1]]\nHi\n"u8.ToArray()).IsConversation);

        // What Word calls "Unicode text".
        Assert.Equal("Perché no", Open("word.txt", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("Perché no")]).Text);
    }

    [Theory]
    [InlineData("paper.pdf")]
    [InlineData("paper")]
    [InlineData("paper.txt")]
    public void APdfIsLeftToTheMembersAndCalledOne(string name)
    {
        SourceText source = Open(name, "%PDF-1.7\n\0\u0001"u8.ToArray());
        Assert.Null(source.Text);

        PieceStore pieces = new(Path.Combine(folder, "run"));
        pieces.KeepFile("source", source.Path, kind: ".pdf");
        Assert.Equal("source.pdf", Path.GetFileName(pieces.FindFile("source")));
    }

    [Theory]
    [InlineData("PK\u0003\u0004\0\0word", "neither text nor a PDF")]
    [InlineData(" \n\t", "is empty")]
    [InlineData("", "is empty")]
    public void WhatNobodyCouldReadIsRefusedBeforeAnyoneIsPaid(string content, string reason) =>
        Assert.Contains(reason, Assert.Throws<MetaconcertException>(() => Open("x.docx", Encoding.UTF8.GetBytes(content))).Message, StringComparison.Ordinal);

    [Fact]
    public void ATextTooLongToBeReadWholeIsRefused() =>
        Assert.Contains("too long to be read whole", Assert.Throws<MetaconcertException>(() => Open("long.md", Encoding.UTF8.GetBytes(new string('a', 400_001)))).Message, StringComparison.Ordinal);

    [Fact]
    public void AFolderAndAMissingFileAreNamed()
    {
        Assert.Contains("is a folder", Assert.Throws<MetaconcertException>(() => SourceText.Open(new RealPlatform(), folder)).Message, StringComparison.Ordinal);
        Assert.Contains("no such file", Assert.Throws<MetaconcertException>(() => SourceText.Open(new RealPlatform(), Path.Combine(folder, "none.md"))).Message, StringComparison.Ordinal);
    }
}
