using System.Text.Json;
using Claustrum.Core;
using Claustrum.Core.Backends;
using Claustrum.Core.Config;
using Claustrum.Core.Jobs;
using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// Runs one member: composes its message, starts it sealed, cuts its answer and files the pieces. Everything a member is given goes through
// here, and here is where a held passage stops it.
internal sealed class MemberRunner(Runner runner, RunFolder folder, BackendConfig? backendConfig = null, TimeSpan? timeout = null)
{
    // The one backend whose start is sealed and measured; Runner refuses any other for a sealed role.
    private const string Backend = "claude";

    // A member with a shell reads and runs; what the repository's history looks like afterwards is the person's business (the members' own
    // CONTRACT PRECEDENCE says so too, and this does not depend on their keeping to it).
    private static readonly string[] versionControl =
        ["git push", "git commit", "git checkout", "git switch", "git reset", "git restore", "git stash", "git clean", "git rebase", "git merge"];

    /// <summary>Files no member may open where the person keeps them: the text under examination can lie in the repository a member works in.</summary>
    public string[] ClosedFiles { get; init; } = [];

    /// <summary>The person's leave to send a passage of a held piece. Null on a path that never asks, where such a message is not sent.</summary>
    public Func<HeldPassage, bool>? Allowed { get; init; }

    // workingDirectory is the code a member reads or changes; null puts it in a room with only the files its message names.
    public async Task<MemberAnswer> RunAsync(MemberFile member, string[] mayBeAbsent, string? workingDirectory, CancellationToken cancellationToken)
    {
        // Its room is inside the run folder, and a shell there is two steps from the held pieces.
        if (member.RunsCommands && workingDirectory is null)
            throw new MetaconcertException($"{member.Name} runs commands, so it needs a repository to work in");

        (JobPaths job, string room) = folder.Next(member.Name);
        string cwd = workingDirectory ?? room;
        ComposedMessage message = folder.Pieces.Together(() => Prepare(member, mayBeAbsent, workingDirectory, room));

        RunRequest request = new(
            Role: member.Name, Brief: message.Text, BriefFile: null, Cwd: cwd, Backend: Backend, Model: member.Model, Effort: null,
            Permission: null, BudgetUsd: null, Timeout: timeout, ResumeSession: null, AttachFiles: [], Env: [], Stream: false);
        RunOptions options = new(
            DiffByteCapBytes: 0, BackendConfig: backendConfig,
            OnProcessStarted: (pid, started) => folder.Started(new MemberProcess(job.Id, member.Name, pid, started)));
        RunResult result = await runner.RunAsync(request, RoleOf(member, ClosedFiles), options, job, cancellationToken);
        folder.Ended(job.Id);

        RunStatus status = result.Status;
        // With no failure of its own to report, Runner gives the member's last message, and a member's words go to no terminal and no ledger.
        string? error = result.Error is { } said && said == result.FinalMessage ? ProvidersRefusal(result) : result.Error;
        CutOutput cut = new([], member.Produces, [], []);
        try
        {
            if (status is RunStatus.Success or RunStatus.SuccessWithIssues)
                cut = OutputCutter.Cut(member, result.FinalMessage);
        }
        catch (MetaconcertException uncuttable)
        {
            // It answered and it cost what it cost: the receipt says both, and no piece is taken from an answer nobody can cut for sure.
            (status, error) = (RunStatus.Failed, uncuttable.Message);
        }

        MemberReceipt receipt = new(
            member.Name, member.Model, status, message.Sent, message.Absent, message.Copies, [.. cut.Pieces.Keys], cut.Missing, cut.Unrouted.Length, cut.CutShort,
            result.DurationSeconds, result.CostUsd);
        folder.AddReceipt(JsonSerializer.Serialize(receipt, MetaconcertJsonContext.Default.MemberReceipt));

        // After the receipt, which must not be lost to a full disk. A run that never started has nothing to put in the place of an earlier one.
        if (result.DurationSeconds > 0)
            folder.Pieces.Replace(member.Produces, cut.Pieces);

        return new MemberAnswer(receipt, result.FinalMessage, error, cut.Pieces);
    }

    // What the provider said, when the run failed because it refused. `ErrorDetail` of any other failure is the member's text again.
    private static string? ProvidersRefusal(RunResult result)
    {
        return result.ErrorKind is { } kind && ProviderErrors.IsProviderSide(kind) ? result.ErrorDetail : null;
    }

    private ComposedMessage Prepare(MemberFile member, string[] mayBeAbsent, string? workingDirectory, string room)
    {
        ComposedMessage message = MessageComposer.Compose(member, folder.Pieces, room, mayBeAbsent);

        HeldPassage[] stopped = [.. message.Copies
            .Where(copy => HeldPieces.Contains(copy.Withheld))
            .Select(PassageOf)
            .Where(passage => Allowed?.Invoke(passage) != true)];
        if (stopped.Length > 0)
        {
            string where = string.Join(", ", stopped.Select(passage => $"{passage.Withheld} in {passage.SentIn}"));
            throw new MetaconcertException($"{member.Name} was not started: its message repeats a passage of {where}") { Held = stopped };
        }

        // A sealed member reads inside its working directory only, and a private file has no business in the repository.
        if (workingDirectory is not null && message.Files.Count > 0)
            throw new MetaconcertException($"{member.Name} works in a repository, so it cannot be given a file of its own");

        foreach ((string from, string to) in message.Files)
            File.Copy(from, to);
        return message;
    }

    private HeldPassage PassageOf(CopiedPassage copy)
    {
        string sent = folder.Pieces.Find(copy.SentIn) ?? (folder.Pieces.FindFile(copy.SentIn) is { } file ? File.ReadAllText(file) : "");
        return new HeldPassage(copy.Withheld, copy.SentIn, CopyCheck.Passages(folder.Pieces.Held()[copy.Withheld], sent));
    }

    // The level only labels the run for the receipt and the trace: a sealed start takes its tools from the member's list, not from here.
    private static ResolvedRole RoleOf(MemberFile member, string[] closedFiles)
    {
        PermissionLevel level = (member.Edits, member.RunsCommands) switch
        {
            (true, true) => PermissionLevel.EditShell,
            (true, false) => PermissionLevel.Edit,
            (false, true) => PermissionLevel.Shell,
            _ => PermissionLevel.ReadOnly,
        };
        return new ResolvedRole(
            member.Name, member.SystemPrompt, Backend, member.Model, member.Effort, new PermissionPolicy(level, member.RunsCommands ? versionControl : []), Blind: false, HasReport: false,
            RoleSource: "metaconcert", Sealed: new SealedStart(member.Tools) { ClosedFiles = closedFiles });
    }
}
