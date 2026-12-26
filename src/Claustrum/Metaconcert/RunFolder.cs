using System.Globalization;
using System.Security.Cryptography;
using Claustrum.Core.Jobs;
using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

/// <summary>
/// Everything one run writes: <c>~/.claustrum/metaconcert/&lt;run&gt;/</c>, readable by its owner only. Not the job store, which keeps the
/// last 200 jobs with their full text: what is examined here is often private, and this folder can be deleted as one thing.
/// </summary>
internal sealed class RunFolder
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly Lock receiptsGate = new();
    private int started;

    private RunFolder(string id, string path)
    {
        Id = id;
        Path = path;
        Pieces = new PieceStore(path);
    }

    public string Id { get; }

    public string Path { get; }

    public PieceStore Pieces { get; }

    public string Receipts => System.IO.Path.Combine(Path, "receipts.jsonl");

    public static RunFolder Create(IPlatform platform)
    {
        string root = System.IO.Path.Combine(JobDirectory.ResolveHome(platform), "metaconcert");
        CreateOwnerOnly(root);

        string id;
        do
            id = $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}";
        while (Directory.Exists(System.IO.Path.Combine(root, id)));

        string path = System.IO.Path.Combine(root, id);
        CreateOwnerOnly(path);
        return new RunFolder(id, path);
    }

    /// <summary>A run that exists, for the process that goes on with it; null when <paramref name="id"/> is not a run's id or there is none.</summary>
    public static RunFolder? Open(IPlatform platform, string id)
    {
        // The shape is checked before the id is part of a path: `forget` deletes what it names.
        if (!JobDirectory.IsJobId(id))
            return null;

        string path = System.IO.Path.Combine(JobDirectory.ResolveHome(platform), "metaconcert", id);
        if (!Directory.Exists(path))
            return null;

        RunFolder folder = new(id, path);
        folder.started = folder.LastMember();
        return folder;
    }

    /// <summary>
    /// A numbered job folder for the next member, and its room: the empty folder a sealed member works in, which holds only the files its message names.
    /// </summary>
    public (JobPaths Job, string Room) Next(string member)
    {
        string name = $"{Interlocked.Increment(ref started):00}-{PieceName.Checked(member)}";
        string job = System.IO.Path.Combine(Path, "jobs", name);
        string room = System.IO.Path.Combine(Path, "rooms", name);
        Directory.CreateDirectory(job);
        Directory.CreateDirectory(room);
        return (JobDirectory.PathsIn(name, job), room);
    }

    public void AddReceipt(string line)
    {
        lock (receiptsGate)
            File.AppendAllText(Receipts, line + "\n");
    }

    // Where the numbering of job folders got to: a later process must not write into an earlier member's.
    private int LastMember()
    {
        string jobs = System.IO.Path.Combine(Path, "jobs");
        return !Directory.Exists(jobs)
            ? 0
            : Directory.EnumerateDirectories(jobs)
                .Select(job => int.TryParse(System.IO.Path.GetFileName(job).Split('-')[0], CultureInfo.InvariantCulture, out int number) ? number : 0)
                .DefaultIfEmpty(0)
                .Max();
    }

    public void Delete() => Directory.Delete(Path, recursive: true);

    /// <summary>Deletes everything somebody wrote and keeps the receipts, which quote nobody.</summary>
    public void Forget()
    {
        foreach (string entry in Directory.EnumerateDirectories(Path))
            Directory.Delete(entry, recursive: true);
        if (!File.Exists(Receipts))
            Directory.Delete(Path);
    }

    // Windows has no mode to set: the folder inherits its parent's ACL, which is the owner's only while the home is inside the user profile.
    public static void CreateOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, OwnerOnly);
    }
}
