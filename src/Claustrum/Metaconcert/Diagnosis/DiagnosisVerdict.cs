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

    public static string Mode(DiagnosisState state, bool hunch) => hunch ? "A" : state.EarlierClaim ? "B" : "C";
}
