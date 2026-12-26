using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert;

public sealed class MessageComposerTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("claustrum-mc-").FullName;

    public void Dispose() => TempTree.Delete(folder);

    private static string Marker(string piece) => $"marker-of-{piece}-kite";

    // Every name any member receives, withholds or produces, each with its own marker: a message may carry the markers of its `receives` and no other.
    [Fact]
    public void NoMessageCarriesAMarkerOfAPieceTheMemberDoesNotReceive()
    {
        MemberFile[] members = [.. MemberLibrary.Embedded().Members.Values];
        string[] names = [.. members.SelectMany(member => member.Receives.Concat(member.Never).Concat(member.Produces)).Append("human-estimate").Distinct(StringComparer.Ordinal)];
        PieceStore pieces = new(folder);
        foreach (string name in names)
            pieces.Keep(name, Marker(name));

        foreach (MemberFile member in members)
        {
            string message = MessageComposer.Compose(member, pieces, folder, []).Text;

            Assert.Equal(member.Receives.Order(StringComparer.Ordinal), names.Where(name => message.Contains(Marker(name), StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void AMessageIsThePiecesAndTheirNamesAndNothingElse()
    {
        PieceStore pieces = new(folder);
        pieces.Keep("problem", "The need.");
        pieces.Keep("language", "it");
        pieces.Keep("idea", "The secret.");

        ComposedMessage message = MessageComposer.Compose(TestMembers.Parse(receives: "problem, focus, language"), pieces, folder, ["focus"]);

        Assert.Equal("<problem>\nThe need.\n</problem>\n\n<language>\nit\n</language>\n\n", message.Text);
        Assert.Equal(["problem", "language"], message.Sent.Select(piece => piece.Name));
        Assert.Equal(["focus"], message.Absent);
    }

    [Fact]
    public void APieceTheRunCannotDoWithoutStopsTheMessage() =>
        Assert.Equal(
            "mc-test needs problem, which this run does not have",
            Assert.Throws<MetaconcertException>(() => MessageComposer.Compose(TestMembers.Parse(), new PieceStore(folder), folder, [])).Message);

    // A member built without the parser, which refuses such a file on its own.
    [Fact]
    public void AHeldPieceIsRefusedEvenWhenTheContractAsksForIt()
    {
        PieceStore pieces = new(folder);
        pieces.Keep("quarantine", "the cache");
        MemberFile asking = TestMembers.Parse() with { Receives = ["quarantine"] };

        Assert.Contains("goes to no member", Assert.Throws<MetaconcertException>(() => MessageComposer.Compose(asking, pieces, folder, [])).Message, StringComparison.Ordinal);
        Assert.Null(pieces.Find("quarantine"));
        Assert.Equal("the cache", pieces.Held()["quarantine"]);
    }

    [Fact]
    public void ACopyOfAWithheldTextIsReportedWithoutItsWords()
    {
        PieceStore pieces = new(folder);
        pieces.Keep("problem", "People cannot order at night, and we should open a shop in the station near them.");
        pieces.Keep("idea", "1. We should open a shop in the station near them.");

        ComposedMessage message = MessageComposer.Compose(TestMembers.Parse(), pieces, folder, []);

        Assert.Equal([new CopiedPassage("idea", "problem", 10)], message.Copies);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("Problem")]
    [InlineData("")]
    [InlineData("a/b")]
    public void APieceNameIsNeverAPath(string name) => Assert.Throws<MetaconcertException>(() => new PieceStore(folder).Keep(name, "x"));
}
