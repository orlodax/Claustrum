using System.Globalization;
using System.Text;

namespace Claustrum.Metaconcert;

// What a run leaves the person when it is over: what was asked for beside what was found, the change and where it is, who was right.
// Nothing here is a member's summary of another: each piece is shown as its author wrote it.
internal static class DiagnosisReport
{
    public static string Write(DiagnosisContext context, DiagnosisState state, string? ledgerRefusal)
    {
        PieceStore pieces = context.Folder.Pieces;
        bool done = state.Ended == DiagnosisState.Reconciled;
        StringBuilder text = new(done
            ? $"Diagnosis {state.Run} is done. Nothing is required of you.\n"
            : $"Diagnosis {state.Run} is over: {state.Ended}.\n");

        if (state.Chosen is not null)
        {
            Hypothesis chosen = DiagnosisSteps.Chosen(state);
            text.Append($"\nThe hypothesis: {DiagnosisText.Plain(chosen.Statement, chosen.Member, state.Hypotheses)}\n");
            text.Append($"Evidence for it: {DiagnosisText.Evidence(state)}.\n");
        }

        Piece("What the change was to meet", pieces.Find("acceptance-criteria"));
        Piece("What the attack found", pieces.Find("findings"));
        Piece("Criteria the builder says it did not meet", Saying(Unmet(context)));
        Piece("How the map differed from the code, by the builder, shown to no member", Saying(pieces.Held().GetValueOrDefault("model-delta")));
        Change(text, context, state);

        text.Append($"\nWho was right: {DiagnosisVerdict.Of(state, pieces.Held().ContainsKey("hunch"))}\n");
        DiagnosisText.Listed(text, "\nNot as planned", [.. state.Defects.Select(defect => $"- {defect}")]);

        MemberReceipt[] receipts = context.Store.Receipts();
        decimal cost = receipts.Sum(receipt => receipt.CostUsd ?? 0);
        double minutes = receipts.Sum(receipt => receipt.DurationSeconds) / 60;
        text.Append($"\nMembers started: {receipts.Length}, ${cost.ToString("0.00", CultureInfo.InvariantCulture)}, ");
        text.Append($"{minutes.ToString("0.0", CultureInfo.InvariantCulture)} minutes of their time.\n");
        text.Append(ledgerRefusal is null
            ? $"Written to {DiagnosisLedger.PathIn(state.Repository)}\n"
            : $"Not written to {DiagnosisLedger.PathIn(state.Repository)}: {ledgerRefusal}\n`claustrum metaconcert continue {state.Run}` tries again.\n");
        text.Append($"\n  claustrum metaconcert show {state.Run}\n  claustrum metaconcert forget {state.Run}\n");
        return text.ToString();

        void Piece(string title, string? content)
        {
            if (!string.IsNullOrWhiteSpace(content))
                text.Append($"\n{title}:\n{TextBlocks.Quoted(content)}\n");
        }
    }

    // A section that says "none" is not shown as one that says something.
    private static string? Saying(string? section) => SectionSays.Something(section) ? section : null;

    private static void Change(StringBuilder text, DiagnosisContext context, DiagnosisState state)
    {
        if (state.Commit is { } commit)
        {
            string branch = DiagnosisSteps.Branch(state.Run);
            text.Append($"\nThe change is on the branch {branch}, at {commit[..Math.Min(12, commit.Length)]}:\n");
            text.Append($"  git -C {state.Repository} diff {state.Base[..Math.Min(12, state.Base.Length)]}..{branch}\n");
        }
        else if (state.CommitFailure is { } refused)
        {
            text.Append($"\nThe change is on no branch, since git refused the commit:\n{TextBlocks.Quoted(refused)}\n");
            text.Append($"It is in {context.Tree.Path}: commit it there before `forget`, or add --discard-change to lose it.\n");
        }
        else
            text.Append("\nNo change was made.\n");
    }

    private static string? Unmet(DiagnosisContext context) =>
        context.Roster.In("build") is [DiagnosisMember builder, ..] && context.Store.Results().LastOrDefault(result => result.Member == builder.Name) is { } built
            ? Sections.Find(built.Text, "UNSATISFIED CRITERIA")
            : null;
}
