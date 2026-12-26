namespace Claustrum.Metaconcert;

// Who was right, by the fixed rules of the design. "Theirs" is the person's hunch, or with none the diagnosis the report already held.
internal static class DiagnosisVerdict
{
    public static string Of(DiagnosisState state, bool hunch)
    {
        if (!hunch && !state.EarlierClaim)
            return "no-comparison";

        TestRun[] tests = [.. state.Tests.Where(test => test.Round == state.RankedRound)];
        if (tests.Length == 0)
            return "unresolved";
        if (state.SameAs is 1)
            return "agreed";
        if (state.SameAs is not int theirs)
            return "diverged";

        return (Last(1), Last(theirs)) switch
        {
            (TestOutcome.Stood, TestOutcome.Died) => "diverged-and-member-was-right",
            (TestOutcome.Died, TestOutcome.Stood) => "diverged-and-human-was-right",
            _ => "diverged",
        };

        TestOutcome? Last(int number) => tests.LastOrDefault(test => test.Number == number)?.Outcome;
    }

    /// <summary>What a verdict says, for a person: the word itself is the ledger's.</summary>
    public static string Meaning(string verdict, bool hunch)
    {
        (string who, string whose) = hunch ? ("You", "yours") : ("The report", "the report's");
        return verdict switch
        {
            "no-comparison" => "Nobody had named a cause before, so there is nothing to compare.",
            "unresolved" => "No test gave a result, so nobody can say.",
            "agreed" => $"{who} named the same cause as the members' first hypothesis.",
            "diverged-and-member-was-right" => $"The members' first hypothesis stood its test, and {whose} was ruled out by one.",
            "diverged-and-human-was-right" => $"The members' first hypothesis was ruled out by a test, and {whose} stood one.",
            _ => $"{who} named another cause than the members' first hypothesis, and no test decided between the two.",
        };
    }

    public static string Mode(DiagnosisState state, bool hunch) => hunch ? "A" : state.EarlierClaim ? "B" : "C";
}
