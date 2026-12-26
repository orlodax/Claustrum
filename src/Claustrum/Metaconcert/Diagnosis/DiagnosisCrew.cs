using System.Globalization;
using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// Runs the members of one step, side by side, and keeps each as it finishes: a step repeated by `continue`, or after a question, starts
// only those that have no kept answer under the same key.
internal sealed class DiagnosisCrew(DiagnosisContext context, MemberRunner runner, Action<string> progress)
{
    // A member with one of these can reach code on its own, so it works in the copy; without, in an empty room with what it is sent.
    private static readonly string[] codeTools = ["Grep", "Glob", "Edit", "Write", "Bash"];

    // `resetTo`: the commit the copy's files are put back to before anybody starts, or null to leave them as they are.
    public async Task<CrewAnswer[]> RunAsync(string key, MemberFile[] members, string? resetTo, CancellationToken cancellationToken)
    {
        Dictionary<string, MemberResult> kept = members
            .Select(member => context.Store.Result(key, member.Name))
            .OfType<MemberResult>()
            .ToDictionary(result => result.Member, StringComparer.Ordinal);
        MemberFile[] waiting = [.. members.Where(member => !kept.ContainsKey(member.Name))];
        if (waiting.Any(WorksInTheCopy))
            await context.Tree.EnsureAsync(resetTo, cancellationToken);

        (CrewAnswer Answer, MetaconcertException? Held)[] finished = await Task.WhenAll(waiting.Select(member => OneAsync(key, member, cancellationToken)));
        cancellationToken.ThrowIfCancellationRequested();
        // A run may wait days for its next answer, and a branch a member checked out would be the person's to wait for.
        if (waiting.Any(WorksInTheCopy))
            await context.Tree.DetachAsync(cancellationToken);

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

    private bool WorksInTheCopy(MemberFile member)
    {
        return member.Tools.Any(codeTools.Contains) && !member.Receives.Any(name => context.Folder.Pieces.FindFile(name) is not null);
    }

    private async Task<(CrewAnswer, MetaconcertException?)> OneAsync(string key, MemberFile member, CancellationToken cancellationToken)
    {
        try
        {
            progress($"{member.Name}: started");
            string? workingDirectory = WorksInTheCopy(member) ? context.Tree.Path : null;
            MemberAnswer answer = await runner.RunAsync(member, context.Roster.MayBeAbsent(), workingDirectory, cancellationToken);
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
