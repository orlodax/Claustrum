using Claustrum.Core.IO;

namespace Claustrum.Core.Platform;

public sealed class RealPlatform : IPlatform
{
    public ClaustrumOs Os { get; } = DetectOs();

    public string HomeDirectory { get; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public IReadOnlyDictionary<string, string> GetEnvironmentVariables()
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            result[(string)entry.Key] = (string?)entry.Value ?? "";
        return result;
    }

    public string[] GetPathEntries() =>
        (GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    public string[] GetPathExtensions() => Os == ClaustrumOs.Windows
        ? (GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)
        : [];

    public bool FileExists(string path) => File.Exists(path);

    public bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    public string ReadAllText(string path) => File.ReadAllText(path);

    internal static IEnumerable<string> EnumerateMarkdownFiles(string directory)
    {
        EnumerationOptions files = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };
        // Installed agents can be symlinked files; don't recurse through directory links or junctions.
        EnumerationOptions directories = new()
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        Stack<string> pending = new([directory]);
        while (pending.TryPop(out string? current))
        {
            foreach (string file in Directory.EnumerateFiles(current, "*.md", files))
                yield return file;
            foreach (string subdirectory in Directory.EnumerateDirectories(current, "*", directories))
                pending.Push(subdirectory);
        }
    }

    public string? ReadRegularFileText(string path, out string? refusal)
    {
        return PlainFile.TryReadAllText(path, out string? text, out refusal) ? text : null;
    }

    public TextReader? OpenRegularFileText(string path, out string? refusal)
    {
        FileStream? stream = PlainFile.OpenRead(path, out refusal);
        if (stream is null)
            return null;

        try
        {
            if (stream.Length <= PlainFile.MaxTextBytes)
                return new StreamReader(stream);

            refusal = "file is too large (over 8 MiB)";
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        stream.Dispose();
        return null;
    }

    private static ClaustrumOs DetectOs()
    {
        if (OperatingSystem.IsWindows())
            return ClaustrumOs.Windows;
        return OperatingSystem.IsMacOS() ? ClaustrumOs.MacOs : ClaustrumOs.Linux;
    }
}
