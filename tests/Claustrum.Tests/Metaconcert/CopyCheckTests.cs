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

    // A copy is one wherever the line, the sentence or the accent is broken.
    [Theory]
    [InlineData("one two three four five six\nseven eight nine ten", "one two three four five six seven eight nine ten", 10)]
    [InlineData("It fails at night. The lock is gone by then.", "it fails at night, the lock is gone by then", 10)]
    [InlineData("perche\u0301 la citta\u0300 e\u0300 cosi\u0300 lontana da qui oggi", "perch\u00E9 la citt\u00E0 \u00E8 cos\u00EC lontana da qui oggi", 9)]
    [InlineData("p\u0159\u00EDli\u0161 \u017Elu\u0165ou\u010Dk\u00FD k\u016F\u0148 stoj\u00ED", "pr\u030Ci\u0301lis\u030C z\u030Clut\u030Couc\u030Cky\u0301 ku\u030An\u030C stoji\u0301 pr\u030Ci\u0301lis\u030C", 0)]
    [InlineData("p\u0159\u00EDli\u0161 \u017Elu\u0165ou\u010Dk\u00FD k\u016F\u0148 stoj\u00ED tam.", "pr\u030Ci\u0301lis\u030C z\u030Clut\u030Couc\u030Cky\u0301 ku\u030An\u030C stoji\u0301 tam", 5)]
    [InlineData("- the token\n  expires too early", "We saw the token expires too early.", 5)]
    [InlineData("\u9501\u5728\u7B2C\u4E8C\u6B21\u4E0A\u4F20\u5B8C\u6210\u4E4B\u524D\u5C31\u5DF2\u7ECF\u8FC7\u671F", "\u6211\u4EEC\u770B\u5230\u9501\u5728\u7B2C\u4E8C\u6B21\u4E0A\u4F20\u5B8C\u6210\u4E4B\u524D\u5C31\u5DF2\u7ECF\u8FC7\u671F\u4E86", 8)]
    public void ACopyIsFoundAcrossLinesSentencesAndSpellings(string withheld, string sent, int words) =>
        Assert.Equal(words, CopyCheck.Find("a", withheld, "b", sent)?.Words ?? 0);

    // What the length costs: a transcript has no punctuation to stop at, and the two texts may be the same one.
    [Fact]
    public void LongTextsWithoutPunctuationAreComparedInSeconds()
    {
        string text = string.Join(' ', Enumerable.Range(0, 60_000).Select(n => $"w{n % 7919}"));
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(60_000, CopyCheck.Find("a", text, "b", text)?.Words);
        Assert.Equal(60_000, CopyCheck.Find("a", string.Concat(Enumerable.Repeat("no ", 60_000)), "b", string.Concat(Enumerable.Repeat("no ", 60_000)))?.Words);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }

    [Theory]
    [InlineData("- The second upload hangs. The retry queue has a lock.")]
    [InlineData("The lock on the queue runs out before the second file is done.")]
    public void SharedWordsAndParaphrasesAreNotCopies(string sent) => Assert.Null(CopyCheck.Find("quarantine", Hunch, "symptom-brief", sent));

    // Two passages about the same place in the code, the same line of a log or the same page.
    [Theory]
    [InlineData("src/Claustrum.Core/Backends/Claude/ClaudeSeal.cs:45")]
    [InlineData("2026-12-26 09:30:31,123 ERROR worker")]
    [InlineData("https://example.org/orders/blob/main/docs/README.md?plain=1#L20")]
    [InlineData("C:\\Users\\u\\orders\\retry_queue\\lock_table.cs")]
    public void NamingTheSameThingIsNotACopy(string thing) =>
        Assert.Null(CopyCheck.Find("quarantine", $"The check in {thing} is wrong.", "symptom-brief", $"- It failed at `{thing}` twice."));

    [Theory]
    [InlineData("They said \"the token expires too early\" twice.", "We saw that the token expires too early.", 5)]
    [InlineData("None stated.", "Constraints: none stated.", 0)]
    public void AShortSentenceCountsOnlyWholeAndNotWhenItSaysNothing(string withheld, string sent, int words) =>
        Assert.Equal(words, CopyCheck.Find("a", withheld, "b", sent)?.Words ?? 0);
}
