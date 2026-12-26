using Claustrum.Core.Platform;
using Claustrum.Roles.Sync;

namespace Claustrum.Metaconcert;

/// <summary>
/// The members of one diagnosis, fixed when it starts and kept with the run, so that an upgrade or an edit between two pauses changes
/// nothing of what the person said go to. <see cref="Origin"/> is where the members at hand came from, and <see cref="NotUsed"/> names
/// each file refused, with the reason.
/// </summary>
internal sealed record DiagnosisRoster(string Origin, DiagnosisMember[] Members, string[] NotUsed)
{
    private static readonly string[] phases = ["intake", "map", "hypothesise", "falsify", "specify", "build", "attack"];

    // Written by the program or read from the repository: a member that produced one of them would overwrite it.
    private static readonly string[] provided =
    [
        "raw-report", "referenced-files", "repo-history", "conventions", "decision", "spec",
        "pre-registered-test", "expected-outcomes", "test-wanted", "replacement-test", "hunch", "human-estimate",
    ];

    // What a member can do without. One that is not there when a message is composed will not come: a step whose writer can still be asked
    // does not pass without it. Not task-signature: a forecaster given none has nothing to match.
    private static readonly string[] dispensable = ["system-map", "acceptance-criteria", "forecast", "observation", "findings", "quarantine", "model-delta"];

    private static readonly string[] testOnly = ["pre-registered-test", "expected-outcomes"];

    // The pieces this path knows, each written in its own phase and nowhere else: a second writer would replace it, and whoever
    // writes a held one is not checked for repeating it.
    private static readonly Dictionary<string, string> writtenIn = new(StringComparer.Ordinal)
    {
        ["symptom-brief"] = "intake",
        ["quarantine"] = "intake",
        ["system-map"] = "map",
        ["task-signature"] = "map",
        ["hypothesis-ranking"] = "hypothesise",
        ["forecast"] = "hypothesise",
        ["observation"] = "falsify",
        ["acceptance-criteria"] = "specify",
        ["diff"] = "build",
        ["map-check"] = "build",
        ["model-delta"] = "build",
        ["findings"] = "attack",
    };

    // What may come of reading the report itself, which says what is suspected.
    private static readonly string[] fromTheReport = ["symptom-brief", "quarantine"];

    // What every run has by the time the phase that reads it comes.
    private static readonly string[] alwaysThere = ["raw-report", "symptom-brief", "decision", "spec"];

    public DiagnosisMember[] In(string phase) => [.. Members.Where(member => member.File.Phase == phase)];

    public DiagnosisMember? Find(string name) => Members.FirstOrDefault(member => member.Name == name);

    // The names a member may receive and go without.
    private static readonly string[] withoutable = ["referenced-files", "repo-history", "conventions", "map-check", "test-wanted", .. dispensable];

    public static string[] MayBeAbsent() => withoutable;

    /// <summary>The parts of the path nobody is there for. Each is reported as missing and none is stood in for.</summary>
    public string[] Missing()
    {
        (bool There, string Lost)[] parts =
        [
            (Writes("system-map"), "nobody draws a map of the system: the hypotheses are written without one"),
            (Writes("forecast"), "nobody forecasts the cost from the repository's history"),
            (In("falsify").Length > 0, "nobody runs the test: no hypothesis can be ruled out"),
            (In("specify").Length > 0, "nobody writes acceptance criteria before the change"),
            (In("build").Length > 0, "nobody builds: the run ends after your choice"),
            (In("attack").Length > 0, "nobody attacks the change"),
        ];
        return [.. parts.Where(part => !part.There).Select(part => part.Lost)];
    }

    private bool Writes(string piece) => Members.Any(member => member.File.Produces.Contains(piece));

    public static DiagnosisRoster Load(IPlatform platform, MemberLibrary library, string repository)
    {
        List<DiagnosisMember> found = [.. library.Members.Values
            .Where(IsForDiagnosis)
            .OrderBy(member => member.Name, StringComparer.Ordinal)
            .Select(member => new DiagnosisMember(member, library.Origin))];
        List<string> notUsed = [];
        AddFromRepository(platform, repository, found, notUsed);
        Drop(found, notUsed, member => Unfit(member.File));

        KeepOne(found, notUsed, member => member.File.Phase == "intake" && member.File.Produces.Contains("symptom-brief"), "write the symptom brief");
        KeepOne(found, notUsed, member => member.File.Phase == "falsify", "run the test");
        KeepOne(found, notUsed, member => member.File.Phase == "build", "build in the same copy");

        HashSet<string> written = [.. provided, .. dispensable, "diff", "map-check", .. found.SelectMany(member => member.File.Produces)];
        Drop(found, notUsed, member => member.File.Receives.Except(written, StringComparer.Ordinal).ToArray() is [_, ..] unknown
            ? $"it receives {string.Join(", ", unknown)}, which no member writes"
            : null);

        // One the run cannot do without, and may have nothing to send or half of it, would stop the run for good: said at the start.
        Drop(found, notUsed, member => Indispensable(member.File) ? Unreliable(member.File) : null);

        DiagnosisRoster roster = new(library.Origin, [.. found], [.. notUsed]);
        if (!roster.In("intake").Any(member => member.File.Produces.Contains("symptom-brief")))
            throw new MetaconcertException($"{library.Origin}: no member turns the report into a symptom brief, so no member could be given anything{Refused(notUsed)}");
        if (!roster.In("hypothesise").Any(member => member.File.Produces.Contains("hypothesis-ranking")))
            throw new MetaconcertException($"{library.Origin}: no member writes hypotheses, so there would be nothing to choose{Refused(notUsed)}");
        return roster;
    }

    private static bool IsForDiagnosis(MemberFile member) => member.Domain is "code" or "any";

    private static bool Indispensable(MemberFile member)
    {
        return member.Phase == "build" || member.Produces.Contains("symptom-brief") || member.Produces.Contains("hypothesis-ranking");
    }

    private static string? Unreliable(MemberFile member)
    {
        if (!member.Receives.Any(alwaysThere.Contains))
            return $"it receives none of {string.Join(", ", alwaysThere)}, so it may be given nothing, and the run cannot go on without it";

        return member.Receives.Except([.. alwaysThere, .. withoutable], StringComparer.Ordinal).ToArray() is [_, ..] unsure
            ? $"it receives {string.Join(", ", unsure)}, which a run may lack, and the run cannot go on without this member"
            : null;
    }

    private static string Refused(List<string> notUsed) => notUsed.Count == 0 ? "" : $"\nNot used:\n  {string.Join("\n  ", notUsed)}";

    // The repository's own members join, and one that shares a name with a member at hand replaces it (metaconcert's SKILL.md).
    private static void AddFromRepository(IPlatform platform, string repository, List<DiagnosisMember> found, List<string> notUsed)
    {
        string folder = Path.Combine(repository, ".claude", "agents");
        if (!Directory.Exists(folder))
            return;

        SyncRoot fence = SyncRoot.Repo(repository);
        foreach (string path in Directory.EnumerateFiles(folder, "mc-*.md").Order(StringComparer.Ordinal))
        {
            string shown = $".claude/agents/{Path.GetFileName(path)}";
            if (Read(platform, fence, path, shown, notUsed) is not { } member || !IsForDiagnosis(member))
                continue;

            if (found.Any(other => other.FromRepository && other.Name == member.Name))
            {
                notUsed.Add($"{shown}: another file of this repository is named {member.Name}");
                continue;
            }

            bool replaces = found.RemoveAll(other => other.Name == member.Name) > 0;
            found.Add(new DiagnosisMember(member, shown, FromRepository: true, replaces));
        }
    }

    // A member file's text becomes a system prompt that is sent away, so it is read from inside the repository only.
    private static MemberFile? Read(IPlatform platform, SyncRoot fence, string path, string shown, List<string> notUsed)
    {
        try
        {
            if (fence.Escapes(path))
                notUsed.Add($"{shown}: it resolves outside the repository");
            else if (platform.ReadRegularFileText(path, out string? refusal) is { } text)
                return MemberFileParser.Parse(text, shown);
            else
                notUsed.Add($"{shown}: {refusal}");
        }
        catch (Exception ex) when (ex is MetaconcertException or IOException or UnauthorizedAccessException)
        {
            notUsed.Add(ex.Message);
        }

        return null;
    }

    private static string? Unfit(MemberFile member)
    {
        if (!phases.Contains(member.Phase, StringComparer.Ordinal))
            return member.Phase == "ledger" ? "the ledger is written by Claustrum and no member takes it" : $"'{member.Phase}' is no phase of this path";
        if (member.Receives.Contains("hypothesis-ranking"))
            return "it receives hypothesis-ranking, whose reasoning goes to no member";
        if (member.Produces.Intersect(provided, StringComparer.Ordinal).ToArray() is [_, ..] taken)
            return $"it produces {string.Join(", ", taken)}, which Claustrum writes itself";
        if (member.Produces.Where(piece => writtenIn.TryGetValue(piece, out string? phase) && phase != member.Phase).ToArray() is [_, ..] elsewhere)
            return $"it produces {string.Join(", ", elsewhere.Select(piece => $"{piece}, which is written in {writtenIn[piece]} only"))}";
        if (member.Receives.Contains("raw-report") && member.Phase != "intake")
            return "it receives raw-report, which holds what is suspected and is read in intake only";
        if (member.Receives.Contains("raw-report") && member.Produces.Except(fromTheReport, StringComparer.Ordinal).Any())
            return "it receives raw-report, so it may write the symptom brief and the quarantine and nothing a later member could read the suspicion in";
        return member.Phase == "falsify" && (member.Receives.Except(testOnly, StringComparer.Ordinal).Any() || !member.Produces.Contains("observation"))
            ? "a member that runs the test receives the test and its outcomes only, and writes an observation"
            : null;
    }

    private static void Drop(List<DiagnosisMember> found, List<string> notUsed, Func<DiagnosisMember, string?> why)
    {
        foreach (DiagnosisMember member in found.ToArray())
        {
            if (why(member) is not { } reason)
                continue;

            found.Remove(member);
            notUsed.Add($"{member.Name} ({member.Origin}): {reason}");
        }
    }

    // Two of these would work against each other in one copy, or give two briefs: the repository's own wins, else nobody does.
    private static void KeepOne(List<DiagnosisMember> found, List<string> notUsed, Func<DiagnosisMember, bool> does, string job)
    {
        DiagnosisMember[] several = [.. found.Where(does)];
        if (several.Length < 2)
            return;

        if (several.Where(member => member.FromRepository).ToArray() is not [DiagnosisMember own])
            throw new MetaconcertException($"{string.Join(", ", several.Select(member => member.Name))} would all {job}, and only one may");

        Drop(found, notUsed, member => member != own && does(member) ? $"{own.Name} from this repository does that" : null);
    }
}
