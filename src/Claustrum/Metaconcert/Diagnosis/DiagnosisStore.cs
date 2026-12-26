using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Claustrum.Core.IO;

namespace Claustrum.Metaconcert;

// What a run keeps between processes, beside its pieces: where it is, who is in it, each finished member, each question and its answer.
// Every file is written whole or not at all, so a process killed at any point leaves a run that can go on.
internal sealed class DiagnosisStore(RunFolder folder)
{
    private string StatePath => Path.Combine(folder.Path, "state.json");

    public bool Exists => File.Exists(StatePath);

    public DiagnosisState Load()
    {
        return Read(StatePath, MetaconcertJsonContext.Default.DiagnosisState) ?? throw new MetaconcertException($"run {folder.Id} is not a diagnosis, or its state is gone");
    }

    public void Save(DiagnosisState state) => Write(StatePath, state, MetaconcertJsonContext.Default.DiagnosisState);

    public DiagnosisRoster Roster()
    {
        return Read(Path.Combine(folder.Path, "members.json"), MetaconcertJsonContext.Default.DiagnosisRoster)
            ?? throw new MetaconcertException($"run {folder.Id} has lost the list of its members");
    }

    public void Save(DiagnosisRoster roster) => Write(Path.Combine(folder.Path, "members.json"), roster, MetaconcertJsonContext.Default.DiagnosisRoster);

    public MemberResult? Result(string key, string member) => Read(ResultPath(key, member), MetaconcertJsonContext.Default.MemberResult);

    public void Save(string key, MemberResult result) => Write(ResultPath(key, result.Member), result, MetaconcertJsonContext.Default.MemberResult);

    public void Discard(string key, string member)
    {
        string path = ResultPath(key, member);
        if (File.Exists(path))
            File.Delete(path);
    }

    public void WritePause(DiagnosisPause pause, string text) => WriteText(Path.Combine(folder.Path, "pauses", $"{pause.Id}.md"), text);

    public string PauseText(DiagnosisPause pause) => File.ReadAllText(Path.Combine(folder.Path, "pauses", $"{pause.Id}.md"));

    public void WriteFinal(string text) => WriteText(Path.Combine(folder.Path, "final.md"), text);

    /// <summary>The report of an ended run; null when the process died before it could be written.</summary>
    public string? Final()
    {
        string path = Path.Combine(folder.Path, "final.md");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>What each member of the run was given and cost, in the order they finished.</summary>
    public MemberReceipt[] Receipts()
    {
        return !File.Exists(folder.Receipts)
            ? []
            : [.. File.ReadAllLines(folder.Receipts).Select(line => JsonSerializer.Deserialize(line, MetaconcertJsonContext.Default.MemberReceipt)).OfType<MemberReceipt>()];
    }

    /// <summary>Every answer the run keeps, of every step.</summary>
    public MemberResult[] Results()
    {
        string done = Path.Combine(folder.Path, "done");
        return !Directory.Exists(done)
            ? []
            : [.. Directory.EnumerateFiles(done, "*.json", SearchOption.AllDirectories).Select(path => Read(path, MetaconcertJsonContext.Default.MemberResult)).OfType<MemberResult>()];
    }

    /// <summary>Takes the pause for one answer: false when another has it, whether or not that one's process got to act on it.</summary>
    public bool Claim(DiagnosisAnswer answer)
    {
        string path = AnswerPath(answer.Pause);
        Directory.CreateDirectory(Path.Combine(folder.Path, "answers"));
        return AtomicFile.TryCreate(path, JsonSerializer.Serialize(answer, MetaconcertJsonContext.Default.DiagnosisAnswer));
    }

    public DiagnosisAnswer? Claimed(DiagnosisPause pause) => Read(AnswerPath(pause.Id), MetaconcertJsonContext.Default.DiagnosisAnswer);

    /// <summary>
    /// The one process that may move the run, held until it is disposed; null when another has it. The system lets it go when a
    /// process dies, so a killed one leaves no run locked.
    /// </summary>
    public FileStream? TryLock()
    {
        try
        {
            return new FileStream(Path.Combine(folder.Path, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private string ResultPath(string key, string member) => Path.Combine(folder.Path, "done", key, $"{PieceName.Checked(member)}.json");

    private string AnswerPath(string pause) => Path.Combine(folder.Path, "answers", $"{PieceName.Checked(pause)}.json");

    private static T? Read<T>(string path, JsonTypeInfo<T> type)
        where T : class => File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), type) : null;

    private static void Write<T>(string path, T value, JsonTypeInfo<T> type) => WriteText(path, JsonSerializer.Serialize(value, type));

    private static void WriteText(string path, string text)
    {
        // Every path here is inside the run folder, so it has a directory.
        if (Path.GetDirectoryName(path) is { } parent)
            Directory.CreateDirectory(parent);
        AtomicFile.WriteAllText(path, text);
    }
}
