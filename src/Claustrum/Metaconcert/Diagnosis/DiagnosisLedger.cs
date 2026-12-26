using System.Globalization;
using System.Text;
using Claustrum.Core.IO;
using Claustrum.Roles.Sync;

namespace Claustrum.Metaconcert;

// The entry a run leaves in `.metaconcert/ledger.md` of the person's repository, the one file it writes there. Every field has something
// or says "none": read later, an absent field and an empty one look the same and mean opposite things.
internal static class DiagnosisLedger
{
    private static readonly string[] severities = ["blocker", "serious", "minor", "nit"];

    public static string PathIn(string repository) => Path.Combine(repository, ".metaconcert", "ledger.md");

    /// <summary>Adds the run's entry; the reason when the file cannot be written. An entry already there is left alone.</summary>
    public static string? Append(DiagnosisContext context, DiagnosisState state)
    {
        string path = PathIn(state.Repository);
        try
        {
            // A link in a repository somebody else wrote must not carry the entry out of it.
            if (SyncRoot.Repo(state.Repository).Escapes(path))
                return "it resolves outside the repository";

            Directory.CreateDirectory(Path.Combine(state.Repository, ".metaconcert"));
            string present = "";
            if (File.Exists(path))
            {
                if (!PlainFile.TryReadAllText(path, out string? read, out string? unread))
                    return unread;
                present = read;
            }

            if (present.Contains($"· {state.Run}\n", StringComparison.Ordinal))
                return null;

            string entry = (present.Length > 0 ? "\n" : "") + Entry(context, state);
            return PlainFile.TryWriteAllText(path, entry, FileMode.Append, out string? refusal) ? null : refusal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static string Entry(DiagnosisContext context, DiagnosisState state)
    {
        Dictionary<string, string> held = context.Folder.Pieces.Held();
        bool hunch = held.ContainsKey("hunch");
        MemberReceipt[] receipts = context.Store.Receipts();
        DateTimeOffset now = DateTimeOffset.Now;

        StringBuilder text = new($"## {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} · diagnosis · {state.Run}\n\n");
        Field("domain", "code");
        Field("task", Path.GetFileName(state.Report));
        Field("mode", DiagnosisVerdict.Mode(state, hunch));
        Field("members run", Join(receipts.GroupBy(receipt => receipt.Member).Select(group => group.Count() == 1 ? group.Key : $"{group.Key} (x{group.Count()})")));
        Field("members deselected", "none");
        Field("phase defects", Join(Defects(context, state), "; "));
        Field("wall-clock", $"{Minutes((now - state.Started).TotalSeconds)} minutes, {Minutes(receipts.Sum(receipt => receipt.DurationSeconds))} of them members' time");
        Field("message sizes in bytes, not tokens", Join(receipts
            .GroupBy(receipt => receipt.Member)
            .Select(group => $"{group.Key} {group.Sum(receipt => receipt.Sent.Sum(piece => piece.Bytes))}")));
        Field("contract conflicts", Join(Conflicts(context), "; "));
        Field("verdict", DiagnosisVerdict.Of(state, hunch));
        Block("human estimate", held.GetValueOrDefault("human-estimate"));
        Block("forecast", context.Folder.Pieces.Find("forecast") is { } forecast ? Sections.Find(forecast, "DISTRIBUTION") ?? forecast : null);
        Field("map assumptions that proved load-bearing", "not judged");
        Field("specify against attack", "not judged");
        Field("findings by severity", Severities(context.Folder.Pieces.Find("findings")));
        Block("model-delta", held.GetValueOrDefault("model-delta"));
        Field("tests run", Join(state.Tests.Select(test => $"\"{test.Statement}\": {test.Outcome.ToString().ToLowerInvariant()}"), "; "));
        Field("result", state.Commit is { } commit ? $"branch {state.Branch} at {commit}" : "none");
        Field("ended", state.Ended == DiagnosisState.Reconciled ? "after the attack" : state.Ended ?? "none");
        Field("defects found later", "none");
        return text.ToString();

        void Field(string name, string value) => text.Append($"- {name}: {value.ReplaceLineEndings(" ")}\n");

        // Quoted, so that a heading a member wrote is not read as the next entry of this file.
        void Block(string name, string? content)
        {
            if (string.IsNullOrWhiteSpace(content))
                Field(name, "none");
            else
                text.Append($"- {name}:\n{string.Join('\n', content.ReplaceLineEndings("\n").Trim('\n').Split('\n').Select(line => $"  > {line}"))}\n");
        }
    }

    private static string[] Defects(DiagnosisContext context, DiagnosisState state)
    {
        return [
            .. context.Roster.Missing().Select(missing => $"unstaffed: {missing}"),
            .. state.Defects,
            .. context.Store.Results()
                .Where(result => Owes(context, result.Member) && Sections.Find(result.Text, "CONTRACT CONFLICTS") is null)
                .Select(result => $"{result.Member} owed a CONTRACT CONFLICTS section and wrote none"),
        ];
    }

    private static IEnumerable<string> Conflicts(DiagnosisContext context)
    {
        return context.Store.Results()
            .Where(result => Owes(context, result.Member))
            .Select(result => (result.Member, Said: Sections.Find(result.Text, "CONTRACT CONFLICTS")))
            .Where(result => result.Said is not null)
            .Select(result => $"{result.Member}: {result.Said!.Trim()}")
            .Distinct(StringComparer.Ordinal);
    }

    private static bool Owes(DiagnosisContext context, string member)
    {
        return context.Roster.Find(member)?.File.SystemPrompt.Contains("## CONTRACT PRECEDENCE", StringComparison.Ordinal) == true;
    }

    // Counted from the rows of the findings table: the first cell is the severity.
    private static string Severities(string? findings)
    {
        if (findings is null)
            return "none";

        string[] rows =
        [
            .. findings.ReplaceLineEndings("\n").Split('\n')
                .Where(line => line.TrimStart().StartsWith('|'))
                .Select(line => line.Trim().Trim('|').Split('|')[0].Trim(' ', '*', '_', '`').ToLowerInvariant())
                .Where(severities.Contains),
        ];
        return rows.Length == 0
            ? "none read in a table"
            : string.Join(", ", severities.Where(rows.Contains).Select(severity => $"{severity} {rows.Count(row => row == severity)}"));
    }

    private static string Join(IEnumerable<string> parts, string separator = ", ")
    {
        return string.Join(separator, parts) is { Length: > 0 } joined ? joined : "none";
    }

    private static string Minutes(double seconds) => (seconds / 60).ToString("0.0", CultureInfo.InvariantCulture);
}
