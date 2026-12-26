using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Claustrum.Core.Platform;

namespace Claustrum.Metaconcert;

// The page a person looks at: the template that ships with the members, with this run's data in it. One file, no network.
internal static partial class MapPage
{
    private const string DataMark = "__DATA__";

    public static string Write(ReasoningMap map, string name)
    {
        MapPageData data = new(
            name, map.Plan.Title, map.Plan.Idea, map.Plan.Steps, map.Plan.Same,
            Items: map.Findings.All.ToDictionary(
                item => item.Id,
                item => new MapPageItem(
                    map.Plan.Places[item.Id].Name, map.Plan.Places[item.Id].Step, item.Group, map.ClaimOf(item), WithoutTurns(item.Finding.Text), WithoutTurns(item.Proof)),
                StringComparer.Ordinal),
            map.Findings.First, map.AgentName, map.Language,
            Notes: [.. map.Notes(), .. map.NotesUnder(FindingGroup.Bends), .. map.NotesUnder(FindingGroup.Facts)],
            Titles: TitlesOf(map));

        // The serializer's own encoder writes `<` as \u003C, so nothing in a quote can close the script element it sits in.
        return MemberLibrary.ReadShipped("map/map.html").Replace(DataMark, JsonSerializer.Serialize(data, MetaconcertJsonContext.Default.MapPageData), StringComparison.Ordinal);
    }

    /// <summary>Saves it in <c>~/.metaconcert/maps/</c>, where Metaconcert's own maps are, readable by its owner only, and never over another one.
    /// <paramref name="page"/> gets the name the map is saved under, without its extension.</summary>
    public static string Save(IPlatform platform, Func<string, string> page, DateTime now)
    {
        string folder = Path.Combine(platform.HomeDirectory, ".metaconcert", "maps");
        RunFolder.CreateOwnerOnly(folder);
        string minute = now.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture);
        for (int next = 1; ; next++)
        {
            string name = next == 1 ? minute : $"{minute}-{next}";
            string path = Path.Combine(folder, $"{name}.html");
            string content = page(name);
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            StreamWriter writer;
            try
            {
                writer = new StreamWriter(path, options);
            }
            catch (IOException) when (File.Exists(path) && next < 100)
            {
                // Another run of the same minute has it.
                continue;
            }

            Fill(writer, content, path);
            return path;
        }
    }

    // A full disk leaves no half page behind, and is not mistaken for a name that is taken.
    private static void Fill(StreamWriter writer, string page, string path)
    {
        try
        {
            using (writer)
                writer.Write(page);
        }
        catch (IOException)
        {
            File.Delete(path);
            throw;
        }
    }

    // The names the page's script uses. `you`, `open` and `taken` have a wording of its own there, for a text the reader wrote.
    private static Dictionary<string, string> TitlesOf(ReasoningMap map)
    {
        Dictionary<string, string> titles = HeadingsOf(map);
        if (map.NotMine)
        {
            titles["you"] = map.Words.Author.You;
            titles["open"] = map.Words.Author.Open.Replace("{agent}", map.AgentName, StringComparison.Ordinal);
            titles["taken"] = map.Words.Author.Taken.Replace("{agent}", map.AgentName, StringComparison.Ordinal);
        }

        return titles;
    }

    private static Dictionary<string, string> HeadingsOf(ReasoningMap map) => new(StringComparer.Ordinal)
    {
        ["left"] = map.Words.Left,
        ["right"] = map.Words.Right,
        ["covered"] = map.Words.Covered,
        ["absent"] = MapReport.TitleOf(map, FindingGroup.Absent),
        ["agent"] = MapReport.TitleOf(map, FindingGroup.Agent),
        ["touched"] = MapReport.TitleOf(map, FindingGroup.Touched),
        ["bends"] = MapReport.TitleOf(map, FindingGroup.Bends),
        ["facts"] = MapReport.TitleOf(map, FindingGroup.Facts),
        ["other"] = MapReport.TitleOf(map, FindingGroup.Other),
    };

    // Turn and claim numbers are for the members. Under a quote the page's script turns `[U3]` into who spoke, so there it stays.
    private static string WithoutTurns(string text) => string.Join('\n', text.Split('\n').Select(line =>
    {
        string kept = line.TrimStart().StartsWith('>') ? line.Replace("**", "", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal) : Turn().Replace(line, "");
        return ClaimNumber().Replace(kept, "");
    })).Trim();

    [GeneratedRegex(@"\s*(?:\b(?:in|nel|at|from|da)\s+)?[\[(][UA]\d+[\])]")]
    private static partial Regex Turn();

    [GeneratedRegex(@"\b(?:affermazione|claim) K\d+, *")]
    private static partial Regex ClaimNumber();
}
