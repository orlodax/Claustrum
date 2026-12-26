using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// What has to hold before a test is sent to the member that runs it blind: it can be run, its outcomes say what they mean, and it says
// nothing of which hypothesis it is for. The program does not rewrite a pre-registered test, so one that fails here is not sent.
internal static partial class TestMessage
{
    public static string? Refusal(Hypothesis chosen, Hypothesis[] all)
    {
        if (chosen.Test.Length == 0)
            return "it has no test";
        if (chosen.Outcome.Length == 0)
            return "it does not say what each result of the test would mean";

        string sent = $"{chosen.Test}\n{chosen.Outcome}";
        if (Code().IsMatch(sent) || Numbered().IsMatch(sent))
            return "the test names a hypothesis, and whoever runs it must not know which one it is for";
        if (all.Any(hypothesis => CopyCheck.Find("statement", hypothesis.Statement, "test", sent) is not null))
            return "the test repeats a hypothesis word for word, and whoever runs it must not know which one it is for";

        return OutcomeMap.PKills(chosen.Outcome) is null
            ? "its results are not two, P and Q, of which one rules the hypothesis out and the other leaves it standing"
            : null;
    }

    [GeneratedRegex(@"\bH[0-9]{1,2}\b")]
    private static partial Regex Code();

    [GeneratedRegex(@"\bhypothes[ei]s\s*(?:#|no\.?|number)?\s*[0-9]", RegexOptions.IgnoreCase)]
    private static partial Regex Numbered();
}
