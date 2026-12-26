using System.Reflection;
using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

/// <summary>The members a run can use, by name, and where they came from: the copy built into the binary, or a folder the person named.</summary>
internal sealed record MemberLibrary(string Origin, Dictionary<string, MemberFile> Members)
{
    private const string ResourceRoot = "metaconcert/";

    /// <summary>The members of github.com/orlodax/metaconcert at the commit in <c>metaconcert/COMMIT</c>.</summary>
    public static MemberLibrary Embedded()
    {
        Assembly assembly = typeof(MemberLibrary).Assembly;
        MemberFile[] members = [.. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith($"{ResourceRoot}members/", StringComparison.Ordinal))
            .Select(name => MemberFileParser.Parse(ReadResource(assembly, name), name))];
        return new MemberLibrary($"metaconcert {ReadResource(assembly, $"{ResourceRoot}COMMIT").Trim()}", ByName(members));
    }

    public static MemberLibrary FromFolder(IPlatform platform, string folder)
    {
        if (!Directory.Exists(folder))
            throw new MetaconcertException($"no such members folder: {folder}");

        MemberFile[] members = [.. Directory.EnumerateFiles(folder, "mc-*.md")
            .Order(StringComparer.Ordinal)
            .Select(path => MemberFileParser.Parse(platform.ReadRegularFileText(path, out string? refusal) ?? throw new MetaconcertException($"{path}: {refusal}"), path))];
        return members.Length > 0 ? new MemberLibrary(folder, ByName(members)) : throw new MetaconcertException($"no mc-*.md file in {folder}");
    }

    private static Dictionary<string, MemberFile> ByName(MemberFile[] members)
    {
        string[] twice = [.. members.GroupBy(member => member.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)];
        return twice.Length == 0
            ? members.ToDictionary(member => member.Name, StringComparer.Ordinal)
            : throw new MetaconcertException($"more than one member file is named {string.Join(", ", twice)}");
    }

    /// <summary>A file that ships with the members: the map's page and its fixed sentences.</summary>
    public static string ReadShipped(string name) => ReadResource(typeof(MemberLibrary).Assembly, ResourceRoot + name);

    private static string ReadResource(Assembly assembly, string name)
    {
        using Stream stream = assembly.GetManifestResourceStream(name) ?? throw new MetaconcertException($"'{name}' is not built into this binary");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
