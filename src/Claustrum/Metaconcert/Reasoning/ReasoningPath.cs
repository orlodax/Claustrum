using System.Text.RegularExpressions;
using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// split -> readers, side by side -> compare -> draw. A fixed order and no judgement: what an agent directing this would decide by reading is
// decided here by a word, a label or a missing piece (NOTES.md "Metaconcert: the reasoning path").
internal sealed partial class ReasoningPath
{
    private const string Domain = "reasoning";

    // What a run may lack: the person did not give it, or it belongs to a live run.
    private static readonly string[] mayBeAbsent = ["focus", "new-from", "previous-split", "leaked", "repo-path"];

    // What the reader who must not know the idea is given, and what the mapper is told of the reasoning.
    private static readonly string[] blindParts = ["problem", "constraints"];
    private static readonly string[] drawnParts = ["problem", "idea", "status", "reasons"];
    private static readonly string[] tellingParts = ["idea", "source"];

    private readonly MemberRunner runner;
    private readonly RunFolder folder;
    private readonly Action<string> progress;
    private readonly MemberFile splitter;
    private readonly MemberFile[] readers;
    private readonly MemberFile comparer;
    private readonly MemberFile mapper;
    private string[] absent = mayBeAbsent;

    public ReasoningPath(MemberLibrary library, MemberRunner runner, RunFolder folder, Action<string> progress)
    {
        this.runner = runner;
        this.folder = folder;
        this.progress = progress;

        MemberFile[] members = [.. library.Members.Values.Where(member => member.Domain == Domain)];
        splitter = Only("split");
        readers = [.. members.Where(member => member.Phase == "read")];
        comparer = Only("compare");
        mapper = Only("draw");
        if (readers.Length == 0)
            throw new MetaconcertException($"{library.Origin}: no member reads, so there is nothing to compare or draw");

        MemberFile Only(string phase) => members.Where(member => member.Phase == phase).ToArray() is [MemberFile one]
            ? one
            : throw new MetaconcertException($"{library.Origin}: the reasoning path needs exactly one member with 'domain: {Domain}' and 'phase: {phase}'");
    }

    public async Task<ReasoningOutcome> RunAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        KeepWhatWasGiven(request);

        ReasoningSplit split = await SplitAsync(cancellationToken);
        if (!split.Answer.Succeeded)
            return new ReasoningOutcome(split.Answer.Receipt.Status, $"{splitter.Name}: {ReasonOf(split.Answer)}", Map: null, [], split.Tries);

        string? problem = folder.Pieces.Find("problem");
        string? idea = folder.Pieces.Find("idea");
        if (SaysNoIdea())
            return new ReasoningOutcome(RunStatus.Success, Error: null, Map: null, [splitter.Name], split.Tries);
        if (string.IsNullOrWhiteSpace(problem) || string.IsNullOrWhiteSpace(idea))
            return new ReasoningOutcome(RunStatus.Failed, $"{splitter.Name} wrote no problem or no idea, so no reader can start", Map: null, [splitter.Name], split.Tries);

        absent = [.. mayBeAbsent, .. split.Missing];
        CheckableClaims claims = CheckableClaims.Read(folder.Pieces.Find("claims") ?? "");
        bool checkable = request.Repository is not null || claims.Public.Length > 0;
        bool claimsLost = split.Missing.Contains("claims") && !checkable;
        MemberFile[] started = [.. readers.Where(reader => checkable || !ChecksFacts(reader))];
        Reading reading = await ReadAsync(started, claims, request.Repository, cancellationToken);
        if (reading.Found.Length == 0)
            return new ReasoningOutcome(RunStatus.Failed, "no reader gave an answer that could be used; --keep leaves what they wrote", Map: null, [splitter.Name], split.Tries);

        FindingSet findings = FindingSet.Of(reading.Found, reading.Coverage);
        MapPlan? plan = findings.All.Length == 0 ? null : await DrawAsync(findings, cancellationToken);
        string[] answered =
        [
            splitter.Name,
            .. reading.Found.Select(item => item.Reader.Name),
            .. reading.Coverage.Count == 0 ? Array.Empty<string>() : [comparer.Name],
            .. plan is null ? Array.Empty<string>() : [mapper.Name],
        ];

        string written = plan is null ? $"{problem}\n{idea}" : string.Join('\n', plan.Steps.Select(step => step.Text).Append(plan.Idea));
        string language = MapWords.LanguageOf(request.Language, written);
        MapWords words = MapWords.In(language, request.NotMine);
        ReasoningGaps gaps = reading.Gaps with
        {
            Silent = [.. reading.Gaps.Silent, .. claimsLost ? readers.Where(ChecksFacts).Select(reader => reader.Name) : []],
            Leaked = split.Leaked || reading.Gaps.Leaked,
            LeakUnstated = split.LeakUnstated,
            Clipped = split.Clipped,
            NothingToCheck = !checkable && !claimsLost && claims.Repository.Length == 0 && readers.Any(ChecksFacts),
            RepositoryNotNamed = claims.Repository.Length > 0 && request.Repository is null,
        };
        plan ??= MapPlan.Without(request.Source.Name, problem, idea, words, findings);
        ReasoningMap map = new(plan, findings, gaps, words, language, request.AgentName, request.NotMine);
        return new ReasoningOutcome(RunStatus.Success, Error: null, map, answered, split.Tries);
    }

    // Found: the readers whose answer could be read, one that found nothing included. Coverage: empty when nothing was compared.
    private sealed record Reading((MemberFile Reader, ReaderFindings Read)[] Found, Dictionary<string, Coverage> Coverage, ReasoningGaps Gaps);

    private async Task<Reading> ReadAsync(MemberFile[] started, CheckableClaims claims, string? repository, CancellationToken cancellationToken)
    {
        Dictionary<string, Task<MemberAnswer?>> reading = started.ToDictionary(
            reader => reader.Name,
            reader => TryRunAsync(reader, absent, reader.Receives.Contains("repo-path") ? repository : null, cancellationToken),
            StringComparer.Ordinal);
        Task<MemberAnswer?> comparing = CompareAsync(started, reading, cancellationToken);
        await Task.WhenAll([.. reading.Values, comparing]);
        cancellationToken.ThrowIfCancellationRequested();

        List<(MemberFile Reader, ReaderFindings Read)> found = [];
        List<string> silent = [];
        List<string> garbled = [];
        foreach (MemberFile reader in started)
        {
            if (await reading[reader.Name] is not { } answer)
            {
                silent.Add(reader.Name);
                continue;
            }

            ReaderFindings read = FindingReader.Read(reader, answer.Text);
            bool settledNothing = read.Findings.Length == 0 && !SectionSays.Something(read.Holds) && claims.AnyIn(read.NotChecked, repository is not null);
            if (read.Garbled)
                garbled.Add(reader.Name);
            if (read.Answered && !settledNothing)
                found.Add((reader, read));
            else if (!read.Garbled)
                silent.Add(reader.Name);
            if (read.Garbled || !read.Answered)
                progress($"{reader.Name}: its answer could not be read whole");
        }

        Dictionary<string, Coverage> coverage = await comparing is { } compared ? CoverageReader.Read(compared.Text) : [];
        ReaderFindings[] blind = [.. found.Where(item => IsCompared(item.Reader)).Select(item => item.Read)];
        string[] toCompare = [.. blind.SelectMany(read => read.Findings).Select(finding => finding.Id)];
        if (toCompare.Length > 0 && !toCompare.Any(coverage.ContainsKey))
        {
            silent.Add(comparer.Name);
            coverage = [];
        }

        return new Reading([.. found], coverage, new ReasoningGaps
        {
            Silent = [.. silent],
            Garbled = [.. garbled],
            // Only who was given neither the idea nor the text can tell that the problem alone gives it away.
            Leaked = found.Any(item => item.Read.SaysLeak && !item.Reader.Receives.Intersect(tellingParts).Any()),
            Compared = blind.Length > 0 && toCompare.All(coverage.ContainsKey),
            LeftUnchecked = found.Any(item => claims.AnyIn(item.Read.NotChecked, repository is not null)),
        });
    }

    private void KeepWhatWasGiven(ReasoningRequest request)
    {
        if (request.Source.Text is { } text)
            folder.Pieces.KeepAsFile("source", text);
        else
            folder.Pieces.KeepFile("source", request.Source.Path, kind: ".pdf");

        folder.Pieces.Keep("language", MapWords.Asked(request.Language) switch
        {
            null => "the language of the material you are given",
            "it" => "Italian",
            "en" => "English",
            _ => request.Language?.Trim() ?? "",
        });
        if (request.Focus is { } focus)
            folder.Pieces.Keep("focus", focus);
        if (request.Repository is { } repository)
            folder.Pieces.Keep("repo-path", repository);
    }

    // At most twice: again when the first split gives the idea away, leaves a section out, or has one that could not be told apart. A second try
    // that is worse leaves the first one's pieces.
    private async Task<ReasoningSplit> SplitAsync(CancellationToken cancellationToken)
    {
        MemberAnswer first = await RunAsync(splitter, mayBeAbsent, workingDirectory: null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // A run that never started would not start the second time either.
        if (!first.Succeeded && (first.Receipt.Status != RunStatus.Failed || first.Receipt.DurationSeconds <= 0))
            return SplitOf(first, 1, leaked: false);

        bool leaked = first.Succeeded && SettleSplit();
        ReasoningSplit settled = SplitOf(first, 1, leaked);
        if (first.Succeeded && (SaysNoIdea() || settled is { Leaked: false, Clipped: false, LeakUnstated: false }))
            return settled;

        bool usable = IsUsable();
        Dictionary<string, string> kept = splitter.Produces
            .Select(name => (Name: name, Text: folder.Pieces.Find(name)))
            .Where(piece => piece.Text is not null)
            .ToDictionary(piece => piece.Name, piece => piece.Text ?? "", StringComparer.Ordinal);
        if (leaked)
            folder.Pieces.Keep("leaked", "yes");
        progress(leaked ? "the problem gave the idea away: splitting once more" : "splitting once more");

        MemberAnswer second = await RunAsync(splitter, mayBeAbsent, workingDirectory: null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (second.Succeeded)
            leaked = SettleSplit();
        if (!first.Succeeded || (second.Succeeded && (IsUsable() || !usable)))
            return SplitOf(second, 2, leaked);

        folder.Pieces.Replace(splitter.Produces, kept);
        return settled with { Tries = 2 };
    }

    private ReasoningSplit SplitOf(MemberAnswer answer, int tries, bool leaked)
    {
        string[] missing = [.. splitter.Produces.Where(name => name != "changed" && folder.Pieces.Find(name) is null)];
        return new ReasoningSplit(
            answer, tries, leaked,
            LeakUnstated: !LeakWord().IsMatch(folder.Pieces.Find("leak-check") ?? ""),
            missing,
            Clipped: answer.Receipt.CutShort.Length > 0 || missing.Any(name => name != "leak-check"));
    }

    private bool IsUsable() => !SaysNoIdea() && !string.IsNullOrWhiteSpace(folder.Pieces.Find("problem")) && !string.IsNullOrWhiteSpace(folder.Pieces.Find("idea"));

    private bool SaysNoIdea() => NoIdea().IsMatch(folder.Pieces.Find("idea") ?? "");

    // Only the numbered items of the idea go on: what else is written there is a remark, and a remark about who proposed it reached the critic in
    // the first real run. True when a reader of the problem would guess the idea: the splitter says so, or it copied a passage of it.
    private bool SettleSplit()
    {
        string idea = NumberedItems(folder.Pieces.Find("idea") ?? "");
        if (idea.Length > 0)
            folder.Pieces.Keep("idea", idea);

        return SaysLeak().IsMatch(folder.Pieces.Find("leak-check") ?? "")
            || blindParts.Any(name => CopyCheck.Find("idea", folder.Pieces.Find("idea") ?? "", name, folder.Pieces.Find(name) ?? "") is not null);
    }

    // An item that ends with a colon goes on in the list under it.
    private static string NumberedItems(string idea)
    {
        List<string> kept = [];
        bool goesOn = false;
        foreach (string line in idea.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            bool item = IdeaItem().IsMatch(line);
            goesOn = item ? line.TrimEnd(' ', '*').EndsWith(':') : goesOn && ListLine().IsMatch(line);
            if (item || goesOn)
                kept.Add(line);
        }

        return string.Join('\n', kept);
    }

    // It starts as soon as the readers it compares are done, whatever the others are doing. One of them missing leaves the other to compare.
    private async Task<MemberAnswer?> CompareAsync(MemberFile[] started, Dictionary<string, Task<MemberAnswer?>> reading, CancellationToken cancellationToken)
    {
        MemberFile[] compared = [.. started.Where(IsCompared)];
        await Task.WhenAll(compared.Select(reader => reading[reader.Name]));

        string[] lost = [.. readers.SelectMany(reader => reader.Produces).Intersect(comparer.Receives).Where(name => folder.Pieces.Find(name) is null)];
        bool any = compared.SelectMany(reader => reader.Produces).Intersect(comparer.Receives).Except(lost).Any();
        if (!any || cancellationToken.IsCancellationRequested)
            return null;

        return await TryRunAsync(comparer, [.. absent, .. lost], workingDirectory: null, cancellationToken);
    }

    private async Task<MapPlan?> DrawAsync(FindingSet findings, CancellationToken cancellationToken)
    {
        string[] parts = [.. drawnParts
            .Where(name => folder.Pieces.Find(name) is { Length: > 0 })
            .Select(name => $"### {name.ToUpperInvariant()}\n{folder.Pieces.Find(name)}")];
        folder.Pieces.KeepAsFile("collected", string.Join("\n\n", [.. parts, findings.Collected()]));

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            MemberAnswer? answer = await TryRunAsync(mapper, absent, workingDirectory: null, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (answer is not null && MapPlan.Read(answer.Text, findings) is { } plan)
                return plan;
            if (answer is not null)
                progress($"{mapper.Name}: its map cannot be drawn");
        }

        return null;
    }

    // Null when its part is missing from the run, whatever the reason: the reason goes to the person as it happens, and the run goes on.
    private async Task<MemberAnswer?> TryRunAsync(MemberFile member, string[] mayLack, string? workingDirectory, CancellationToken cancellationToken)
    {
        try
        {
            MemberAnswer answer = await RunAsync(member, mayLack, workingDirectory, cancellationToken);
            return answer.Succeeded ? answer : null;
        }
        catch (MetaconcertException refused)
        {
            progress(refused.Message);
            return null;
        }
    }

    private async Task<MemberAnswer> RunAsync(MemberFile member, string[] mayLack, string? workingDirectory, CancellationToken cancellationToken)
    {
        progress($"{member.Name}: started");
        MemberAnswer answer = await runner.RunAsync(member, mayLack, workingDirectory, cancellationToken);
        string cost = answer.Receipt.CostUsd is { } usd ? $", ${usd:0.00}" : "";
        progress($"{member.Name}: {(answer.Succeeded ? "done" : $"no answer ({ReasonOf(answer)})")}, {answer.Receipt.DurationSeconds:0} s{cost}");
        return answer;
    }

    // One line, and never the stream of a run that was cut off: it holds the text under examination, and this goes to a terminal or a log.
    private static string ReasonOf(MemberAnswer answer) => answer.Receipt.Status switch
    {
        RunStatus.Cancelled => "cancelled",
        RunStatus.Timeout => "timed out",
        _ => answer.Error?.Trim().Split('\n')[0].Trim() is { Length: > 0 } line && line[0] != '{' ? line[..Math.Min(line.Length, 300)] : "it failed; --keep leaves its log",
    };

    private bool IsCompared(MemberFile reader) => reader.Produces.Intersect(comparer.Receives).Any();

    private static bool ChecksFacts(MemberFile reader) => reader.Produces.Contains("verification");

    [GeneratedRegex(@"^\W*NO IDEA\b")]
    private static partial Regex NoIdea();

    [GeneratedRegex(@"^\W*I[0-9]{1,2}\b")]
    private static partial Regex IdeaItem();

    [GeneratedRegex(@"^\W*LEAK\b")]
    private static partial Regex SaysLeak();

    [GeneratedRegex(@"^\W*(?:LEAK|CLEAR)\b")]
    private static partial Regex LeakWord();

    [GeneratedRegex(@"^(?:\s+|[-*+•] |[0-9a-z][.)] )\S")]
    private static partial Regex ListLine();
}
