using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert;

public sealed class CopyCheckTests
{
    private const string Hunch = "A. The reporter thinks the retry queue drops the second upload because its lock expires too early.";

    [Fact]
    public void ALongPassageIsFoundWhateverItsCaseAndLineBreaks()
    {
        CopiedPassage? copy = CopyCheck.Find("quarantine", Hunch, "symptom-brief", "- It hangs, since THE RETRY QUEUE drops\n  the second upload, because its lock expires (twice).");

        Assert.Equal(new CopiedPassage("quarantine", "symptom-brief", 11), copy);
    }

    [Theory]
    [InlineData("- The second upload hangs. The retry queue has a lock.")]
    [InlineData("The lock on the queue runs out before the second file is done.")]
    public void SharedWordsAndParaphrasesAreNotCopies(string sent) => Assert.Null(CopyCheck.Find("quarantine", Hunch, "symptom-brief", sent));

    [Theory]
    [InlineData("They said \"the token expires too early\" twice.", "We saw that the token expires too early.", 5)]
    [InlineData("None stated.", "Constraints: none stated.", 0)]
    public void AShortSentenceCountsOnlyWholeAndNotWhenItSaysNothing(string withheld, string sent, int words) =>
        Assert.Equal(words, CopyCheck.Find("a", withheld, "b", sent)?.Words ?? 0);
}
