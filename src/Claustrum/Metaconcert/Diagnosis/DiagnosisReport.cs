using System.Globalization;
using System.Text;

namespace Claustrum.Metaconcert;

// What a run leaves the person when it is over: what was asked for beside what was found, the change and where it is, who was right.
// Nothing here is a member's summary of another: each piece is shown as its author wrote it.
internal static class DiagnosisReport
{
    // `left`: what is in the copy and on no branch. `ignored`: what git ignores there, which no branch can hold.
    public static string Write(DiagnosisContext context, DiagnosisState state, string? ledgerRefusal, string? left, string[] ignored)
    {
        PieceStore pieces = context.Folder.Pieces;
        bool done = state.Ended == DiagnosisState.Reconciled;
        StringBuilder text = new(done
            ? $"Diagnosis {state.Run} is done. Nothing is required of you.\n"
            : $"Diagnosis {state.Run} is over: {state.Ended}.\n");

        if (state.Chosen is not null)
        {
            Hypothesis chosen = DiagnosisSteps.Chosen(state);
            text.Append($"\nThe hypothesis: {TextBlocks.Hanging(DiagnosisText.Plain(chosen.Statement, chosen.Member, state.Hypotheses))}\n");
            text.Append($"Evidence for it: {DiagnosisText.Evidence(state)}.\n");
            if (DiagnosisText.Standing(state) is { } seen)
                text.Append($"What was seen:\n{DiagnosisText.Observation(context, seen)}\n");
        }

        Piece("What the change was to meet", pieces.Find("acceptance-criteria"));
        Piece("What the attack found", pieces.Find("findings"));
        Piece("Criteria the builder says it did not meet", Saying(Unmet(context, state.Round)));
        Piece("How the map differed from the code, by the builder, shown to no member", Saying(pieces.Held().GetValueOrDefault("model-delta")));
        Change(text, context, state, left, ignored);

        bool hunch = pieces.Held().ContainsKey("hunch");
        string verdict = DiagnosisVerdict.Of(state, hunch);
        text.Append($"\nWho was right: {verdict}. {DiagnosisVerdict.Meaning(verdict, hunch)}\n");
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

    // Where the change is, and what else the copy holds that would go with it.
    private static void Change(StringBuilder text, DiagnosisContext context, DiagnosisState state, string? left, string[] ignored)
    {
        string copy = context.Tree.Path;
        if (state.Commit is { } commit)
        {
            text.Append($"\nThe change is on the branch {state.Branch}, at {commit[..Math.Min(12, commit.Length)]}:\n");
            text.Append($"  git -C {state.Repository} diff {state.Base[..Math.Min(12, state.Base.Length)]}..{state.Branch}\n");
            if (left is not null)
                text.Append($"The copy in {copy} also holds {left}, which the branch does not.\n");
        }
        else if (state.CommitFailure is { } refused)
        {
            text.Append($"\nThe change is on no branch, since git refused the commit:\n{TextBlocks.Quoted(refused)}\n");
            text.Append($"It is in {copy}. Commit it there, and `forget` puts that commit on a branch; `forget --discard-change` loses it.\n");
        }
        else if (left is not null)
        {
            text.Append($"\nThe builder's change is on no branch. The copy in {copy} holds {left}.\n");
            text.Append("Commit it there, and `forget` puts that commit on a branch; `forget --discard-change` loses it.\n");
        }
        else
        {
            text.Append(state.Round > 1 && !state.Built ? "\nNo change is kept: what was built on the map that was drawn again was dropped.\n"
                : ignored.Length > 0 ? "\nNothing git tracks was changed.\n"
                : "\nNo change was made.\n");
        }

        if (ignored.Length > 0)
            text.Append($"The copy in {copy} holds what git ignores, on no branch: {LooseWork.Few(ignored)}. `forget` deletes it.\n");

        foreach (string aside in context.Tree.SetAsideCopies())
            text.Append($"An earlier copy that git could not read is kept in {aside}\n");
    }

    // The last builder of the map the run ended on: an earlier map's builder was answering to other criteria.
    private static string? Unmet(DiagnosisContext context, int round)
    {
        return context.Roster.In("build") is [DiagnosisMember builder, ..] && context.Store.Result($"build-{round}", builder.Name) is { } built
            ? Sections.Find(built.Text, "UNSATISFIED CRITERIA")
            : null;
    }
}
