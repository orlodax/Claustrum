using System.Text;
using Claustrum.Core.IO;
using Claustrum.Roles.Sync;

namespace Claustrum.Roles;

// A repository's own rules, AGENTS.md and CLAUDE.md, for a model that is handed them as text (#55, and Metaconcert's `conventions`). The
// content goes to a third party, hence the fence: a file whose real path leaves the directory is never read. Unix opens by a no-follow
// walk from `/` (no link can be what is read), Windows judges the OPENED handle; hard-linked files are refused (NOTES.md "The api
// backend gets AGENTS.md and CLAUDE.md inlined").
public static class RepositoryRules
{
    public const int CapBytes = 32 * 1024;

    internal static readonly string[] FileNames = ["AGENTS.md", "CLAUDE.md"];

    /// <summary>Both rule files of <paramref name="directory"/>; what could not be read as it should is named in <paramref name="warnings"/>.</summary>
    public static RuleFile[] Read(string directory, List<string> warnings)
    {
        string root = Path.GetFullPath(directory);
        SyncRoot fence = SyncRoot.Repo(root);
        RuleRoot rules = new(fence.RealPath, OpenedFilePath.RootSpelling(fence));
        return [.. FileNames.Select(name => Read(name, Path.Combine(root, name), fence, rules, warnings))];
    }

    internal static RuleFile Read(string name, string path, SyncRoot fence, RuleRoot rules, List<string> warnings)
    {
        if (!File.Exists(path))
            return new RuleFile(name, Present: false);

        if (fence.Escapes(path))
        {
            warnings.Add($"{name} not inlined: {path} resolves outside the working directory ({SyncRoot.Resolve(path)})");
            return new RuleFile(name, Present: true, NotRead: "it resolves outside the working directory");
        }

        try
        {
            using FileStream? stream = Open(path, rules, out string? refusal);
            if (stream is null)
            {
                warnings.Add($"{name} not inlined: {refusal}");
                return new RuleFile(name, Present: true, NotRead: Reason(refusal));
            }

            byte[] buffer = new byte[CapBytes + 1];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (read <= CapBytes)
                return new RuleFile(name, Present: true, Decode(buffer, read));

            // Back off to the start of a character, so the cut never splits a multi-byte sequence.
            int cut = CapBytes;
            while (cut > 0 && (buffer[cut] & 0b1100_0000) == 0b1000_0000)
                cut--;

            warnings.Add($"{name} inlined truncated to {cut} of {stream.Length} bytes");
            return new RuleFile(name, Present: true, $"{Decode(buffer, cut)}\n\n[truncated: the first {cut} of {stream.Length} bytes of {name} are shown]");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"{name} not inlined: {e.Message}");
            return new RuleFile(name, Present: true, NotRead: "it could not be read");
        }
    }

    // The file as a handle that is proven fit to inline, or null with the reason. Unix: the fully resolved path is judged
    // as a string, then opened by a no-follow walk from `/` through the real root, so no link can be what is read and nothing
    // is compared afterwards. Windows: opened first, then the handle's own final path is judged (GetFinalPathNameByHandle)
    // against the root's final spelling fixed beforehand.
    private static FileStream? Open(string path, RuleRoot rules, out string? refusal)
    {
        if (OperatingSystem.IsWindows())
            return OpenAndJudge(path, rules.FinalSpelling, out refusal);

        string real = SyncRoot.Resolve(path, out bool unresolved);
        if (unresolved)
        {
            refusal = $"{PlainFile.Unverifiable} (the real path of the file could not be determined)";
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(rules.Real);
        if (Misfit(real, root) is { } problem)
        {
            refusal = problem;
            return null;
        }

        return PlainFile.OpenNoFollowUnder(root.Length == 0 ? "/" : root, real[(root.Length + 1)..].Split(Path.DirectorySeparatorChar), out refusal);
    }

    private static FileStream? OpenAndJudge(string path, string? root, out string? refusal)
    {
        FileStream? stream = PlainFile.OpenRead(path, out refusal);
        if (stream is null)
            return null;

        string? real = OpenedFilePath.TryGet(stream.SafeFileHandle);
        refusal = real is null || root is null
            ? $"{PlainFile.Unverifiable} (the real path of the opened file could not be determined)"
            : Misfit(real, Path.TrimEndingDirectorySeparator(root));
        if (refusal is null && !stream.CanSeek)
            refusal = $"the opened file is {real}, which is not a regular file";

        refusal ??= OpenedFilePath.HasOtherHardLinks(stream.SafeFileHandle) switch
        {
            true => PlainFile.HardLinked,
            null => $"{PlainFile.Unverifiable} (the hard-link count could not be read)",
            false => null,
        };

        if (refusal is null)
            return stream;

        stream.Dispose();
        return null;
    }

    // Why a resolved path may not be inlined, or null: inside the root, named *.md, with no `.git` component below the
    // root (`AGENTS.md -> .git/config` carries a CI token). The same rules for a plain file and a link.
    private static string? Misfit(string real, string root)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!real.StartsWith(root + Path.DirectorySeparatorChar, comparison))
            return $"the file is {real}, outside the working directory";

        bool inGit = real[(root.Length + 1)..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(PlainFile.IsGitDirName);
        return !inGit && real.EndsWith(".md", comparison) ? null : $"the file is {real}, which is not a regular .md file outside .git";
    }

    private static string Reason(string? refusal) => refusal switch
    {
        PlainFile.NotRegular => "it is not a regular file",
        PlainFile.HardLinked => "it has other hard links",
        not null when refusal.StartsWith(PlainFile.Unverifiable, StringComparison.Ordinal) => PlainFile.Unverifiable,
        _ => "its real path is not a Markdown file inside the working directory",
    };

    private static string Decode(byte[] buffer, int length) => Encoding.UTF8.GetString(buffer, 0, length).Trim('﻿').Trim();
}
