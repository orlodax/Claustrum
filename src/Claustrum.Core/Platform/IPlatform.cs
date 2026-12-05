namespace Claustrum.Core.Platform;

// The one seam that lets BinaryLocator's Windows npm-shim branch and Config's OS-specific config
// path run under xunit on either OS (docs brief item 3). Never read Environment/File directly
// outside RealPlatform — that is what would make those branches untestable cross-platform.
public interface IPlatform
{
    ClaustrumOs Os { get; }
    string HomeDirectory { get; }
    string? GetEnvironmentVariable(string name);
    IReadOnlyDictionary<string, string> GetEnvironmentVariables();
    string[] GetPathEntries();
    string[] GetPathExtensions();
    bool FileExists(string path);
    bool PathExists(string path);
    string ReadAllText(string path);
    IEnumerable<string> EnumerateMarkdownFiles(string directory) => RealPlatform.EnumerateMarkdownFiles(directory);

    // The text of a path inside the repo, or null with the reason when it is not a regular file (or is over
    // PlainFile.MaxTextBytes): a FIFO there blocks ReadAllText forever and /dev/zero never ends (NOTES.md
    // "A pipe, socket or device in place of a repo file"). No default body: a wrapper that forgot to forward it
    // silently fell back to ReadAllText (review 2026-10-14).
    string? ReadRegularFileText(string path, out string? refusal);

    TextReader? OpenRegularFileText(string path, out string? refusal)
    {
        return ReadRegularFileText(path, out refusal) is { } text ? new StringReader(text) : null;
    }
}
