using System.Globalization;
using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// Runs the members of one step, side by side, and keeps each as it finishes: a step repeated by `continue`, or after a question, starts
// only those that have no kept answer under the same key.
internal sealed class DiagnosisCrew(DiagnosisContext context, MemberRunner runner, Action<string> progress)
{
    // A member with one of these can reach code on its own, so it works in the copy; without, in an empty room with what it is sent.
    private static readonly string[] codeTools = ["Grep", "Glob", "Edit", "Write", "Bash"];

    /// <summary>The person has said to drop what the copy holds; used once, by the first step that finds something.</summary>
    public bool DiscardChange { get; set; }

    /// <summary>What was done to the copy that the run's record must say.</summary>
    public List<string> Notes { get; } = [];

    public async Task<CrewAnswer[]> RunAsync(string key, MemberFile[] members, CopyAt copy, CancellationToken cancellationToken)
    {
        Dictionary<string, MemberResult> kept = members
            .Select(member => context.Store.Result(key, member.Name))
            .OfType<MemberResult>()
            .ToDictionary(result => result.Member, StringComparer.Ordinal);
        MemberFile[] waiting = [.. members.Where(member => !kept.ContainsKey(member.Name))];
        bool inCopy = waiting.Any(member => HasSomething(member) && WorksInTheCopy(member));
        if (inCopy)
            await ReadyAsync(copy, agreed: false, cancellationToken);

        (CrewAnswer Answer, MetaconcertException? Held)[] finished;
        try
        {
            finished = await Task.WhenAll(waiting.Select(member => OneAsync(key, member, cancellationToken)));
        }
        finally
        {
            if (inCopy)
                await LeaveAsync(copy);
        }

        cancellationToken.ThrowIfCancellationRequested();

        MetaconcertException[] held = [.. finished.Select(one => one.Held).OfType<MetaconcertException>()];
        if (held.Length > 0)
            throw new MetaconcertException(string.Join("; ", held.Select(one => one.Message))) { Held = [.. held.SelectMany(one => one.Held)] };

        CrewAnswer[] answers =
        [
            .. members.Select(member => kept.TryGetValue(member.Name, out MemberResult? result)
                ? new CrewAnswer(member, result, Failure: null, RunStatus.Success)
                : finished.First(one => one.Answer.Member.Name == member.Name).Answer),
        ];
        File(answers);
        return answers;
    }

    /// <summary>
    /// Puts the copy as the step needs it. Where that would lose something it throws <see cref="CopyHeldException"/>, unless that
    /// was agreed; a commit on no branch is put on one first.
    /// </summary>
    public async Task ReadyAsync(CopyAt copy, bool agreed, CancellationToken cancellationToken)
    {
        LooseWork held = await context.Tree.AtRiskAsync(copy.Commit, copy.Tree, cancellationToken);
        if (!held.Nothing)
        {
            if (!agreed && !DiscardChange)
                throw new CopyHeldException(held);

            if (held.Commit is { } loose)
            {
                string branch = await context.Tree.KeepAsync(context.Folder.Id, loose, cancellationToken);
                Note($"a commit made in the copy was put on {branch} before the copy was put back");
            }

            if (!agreed && held.Files > 0)
                Note($"dropped from the copy, by --discard-change: {LooseWork.Few(held.Names ?? [])}");
            DiscardChange = false;
        }

        await context.Tree.RestoreAsync(copy.Commit, copy.Tree, cancellationToken);
    }

    private void Note(string what)
    {
        progress(what);
        Notes.Add(what);
    }

    // With no token, so that it happens before a cancel is honoured: a branch a member took would stay taken, and what it left behind
    // would look like somebody's work. Only the attack is undone: what it wrote would be mixed into the change.
    private async Task LeaveAsync(CopyAt copy)
    {
        try
        {
            if (copy.Kept)
                await context.Tree.DetachAsync(CancellationToken.None);
            else if (copy.Tree is null)
                await context.Tree.LeaveAsync(copy.Commit, CancellationToken.None);
            else
                await context.Tree.RestoreAsync(copy.Commit, copy.Tree, CancellationToken.None);
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            progress($"the copy could not be put back: {ex.Message}");
        }
    }

    private bool WorksInTheCopy(MemberFile member)
    {
        return member.Tools.Any(codeTools.Contains) && !member.Receives.Any(name => context.Folder.Pieces.FindFile(name) is not null);
    }

    // Nothing of what it receives is in this run, and the run can do without all of it: its message would be empty.
    private bool HasSomething(MemberFile member)
    {
        PieceStore pieces = context.Folder.Pieces;
        return member.Receives.Any(name => pieces.Find(name) is not null || pieces.FindFile(name) is not null)
            || member.Receives.Except(DiagnosisRoster.MayBeAbsent(), StringComparer.Ordinal).Any();
    }

    private async Task<(CrewAnswer, MetaconcertException?)> OneAsync(string key, MemberFile member, CancellationToken cancellationToken)
    {
        try
        {
            if (!HasSomething(member))
            {
                string without = member.Receives.Length == 0 ? "it receives nothing" : $"this run has no {string.Join(" and no ", member.Receives)}";
                progress($"{member.Name}: not started: {without}");
                return (new CrewAnswer(member, Result: null, $"{member.Name} was not started: {without}", RunStatus.Failed, NotStarted: true), null);
            }

            progress($"{member.Name}: started");
            string? workingDirectory = WorksInTheCopy(member) ? context.Tree.Path : null;
            MemberAnswer answer = await runner.RunAsync(member, DiagnosisRoster.MayBeAbsent(), workingDirectory, cancellationToken);
            if (!answer.Succeeded)
            {
                // One that the signal stopped has not failed.
                cancellationToken.ThrowIfCancellationRequested();
                string reason = FailureReason.Of(answer, "it failed; its log is in the run folder");
                progress($"{member.Name}: failed: {reason}");
                return (new CrewAnswer(member, Result: null, $"{member.Name}: {reason}", answer.Receipt.Status), null);
            }

            // Kept before the cancel is looked at: it finished, and it is paid for.
            MemberResult result = new(member.Name, answer.Text, answer.Pieces);
            context.Store.Save(key, result);
            cancellationToken.ThrowIfCancellationRequested();
            string cost = answer.Receipt.CostUsd is { } usd ? $", ${usd.ToString("0.00", CultureInfo.InvariantCulture)}" : "";
            progress($"{member.Name}: done, {answer.Receipt.DurationSeconds.ToString("0", CultureInfo.InvariantCulture)} s{cost}");
            return (new CrewAnswer(member, result, Failure: null, answer.Receipt.Status), null);
        }
        catch (MetaconcertException held) when (held.Held.Length > 0)
        {
            return (new CrewAnswer(member, Result: null, held.Message, RunStatus.Failed), held);
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            progress($"{member.Name}: failed: {ex.Message}");
            return (new CrewAnswer(member, Result: null, $"{member.Name}: {ex.Message}", RunStatus.Failed), null);
        }
    }

    // What each wrote is filed again from what is kept. Two members writing one piece leave both, each under its author's name, where
    // filing each answer as it came would have left whichever finished last.
    private void File(CrewAnswer[] answers)
    {
        foreach (string name in answers.SelectMany(answer => answer.Member.Produces).Distinct(StringComparer.Ordinal))
        {
            (string Member, string Text)[] parts =
            [
                .. answers.Where(answer => answer.Result?.Pieces.ContainsKey(name) == true).Select(answer => (answer.Member.Name, answer.Result!.Pieces[name])),
            ];
            Dictionary<string, string> piece = new(StringComparer.Ordinal);
            if (parts is [(_, string only)])
                piece[name] = only;
            else if (parts.Length > 1)
                piece[name] = string.Join("\n\n", parts.Select(part => $"### From {part.Member}\n\n{part.Text}"));
            context.Folder.Pieces.Replace([name], piece);
        }
    }
}
