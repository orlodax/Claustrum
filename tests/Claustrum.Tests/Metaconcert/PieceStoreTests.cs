using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert;

public sealed class PieceStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("claustrum-mc-").FullName;
    private readonly PieceStore pieces;

    public PieceStoreTests() => pieces = new PieceStore(folder);

    public void Dispose() => TempTree.Delete(folder);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void AnAnswerReplacesEverythingItsMemberProducedBefore()
    {
        string[] produced = ["problem", "idea", "quarantine"];
        pieces.Keep("claims", "K1");
        pieces.Replace(produced, new() { ["problem"] = "one", ["idea"] = "one", ["quarantine"] = "one" });

        pieces.Replace(produced, new() { ["problem"] = "two" });

        Assert.Equal("two", pieces.Find("problem"));
        Assert.Null(pieces.Find("idea"));
        Assert.Empty(pieces.Held());
        Assert.Equal("K1", pieces.Find("claims"));
    }

    [Theory]
    [InlineData("why-we-sell.md", "source.md")]
    [InlineData("notes. Rossi wants to sell the shop", "source")]
    [InlineData("plan.sell-the-shop", "source")]
    [InlineData("plain", "source")]
    public async Task AFilesOwnNameNeverGoesOutAsync(string original, string kept)
    {
        string path = Path.Combine(folder, original);
        await File.WriteAllTextAsync(path, "x", Cancellation);

        pieces.KeepFile("source", path);

        Assert.Equal(kept, Path.GetFileName(pieces.FindFile("source")));
    }

    [Fact]
    public async Task ANameIsTheTextOrTheFileThatCameLastAsync()
    {
        string path = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(path, "x", Cancellation);

        pieces.Keep("source", "text");
        pieces.KeepFile("source", path);
        Assert.Null(pieces.Find("source"));

        pieces.Keep("source", "text");
        Assert.Null(pieces.FindFile("source"));
    }

    // Two pieces filed as one answer: whoever reads them together never sees one of each.
    [Fact]
    public async Task WhoReadsWhileAnAnswerIsFiledSeesOneAnswerAsync()
    {
        string[] texts = [new string('a', 50_000), new string('b', 50_000)];
        FileAnswer(0);
        Task filing = Task.Run(
            () =>
            {
                for (int n = 0; n < 100; n++)
                    FileAnswer(n);
            },
            Cancellation);

        do
        {
            (string? problem, string held) = pieces.Together(() => (pieces.Find("problem"), pieces.Held()["quarantine"]));
            Assert.Equal(50_000, held.Length);
            Assert.True(problem == held, "one piece of each answer");
        }
        while (!filing.IsCompleted);

        await filing;

        void FileAnswer(int n) => pieces.Replace(["problem", "quarantine"], new() { ["problem"] = texts[n % 2], ["quarantine"] = texts[n % 2] });
    }
}
