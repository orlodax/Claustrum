using System.Text.Json;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

/// <summary>
/// The map before it is drawn. Every finding has a name and stands beside a step that exists: one the mapper left out keeps its own
/// sentence as a name and goes to the first step, so nothing a reader found can disappear here.
/// </summary>
internal sealed partial record MapPlan(string Title, string Idea, MapStep[] Steps, Dictionary<string, MapPlace> Places, string[][] Same, bool Drawn)
{
    /// <summary>Null when the answer holds no map that can be drawn; the caller asks once more, then does <see cref="Without"/>.</summary>
    public static MapPlan? Read(string answer, FindingSet findings)
    {
        int start = answer.IndexOf('{');
        int end = answer.LastIndexOf('}');
        if (start < 0 || end < start)
            return null;

        MapDraft? draft;
        try
        {
            draft = JsonSerializer.Deserialize(answer[start..(end + 1)], MetaconcertJsonContext.Default.MapDraft);
        }
        catch (JsonException)
        {
            return null;
        }

        MapStep[] steps = [.. (draft?.Steps ?? []).Select(StepOf).OfType<MapStep>().DistinctBy(step => step.Id)];
        if (draft is null || steps.Length == 0 || string.IsNullOrWhiteSpace(draft.Title) || string.IsNullOrWhiteSpace(draft.Idea))
            return null;

        string[][] same = [.. (draft.Same ?? [])
            .Select(pair => (pair ?? []).OfType<string>().Distinct(StringComparer.Ordinal).ToArray())
            .Where(pair => pair.Length == 2 && ReadersOf(pair, findings).Distinct(StringComparer.Ordinal).Count() == 2)];
        return new MapPlan(draft.Title.Trim(), draft.Idea.Trim(), steps, PlacesOf(findings, draft.Findings ?? [], steps), same, Drawn: true);
    }

    /// <summary>One step, the problem, with every finding beside it: what the person gets when nobody drew the reasoning.</summary>
    public static MapPlan Without(string title, string problem, string idea, MapWords words, FindingSet findings)
    {
        MapStep[] steps = [new("s1", words.Problem, Plain(problem), "human", "")];
        return new MapPlan(title, Plain(idea), steps, PlacesOf(findings, [], steps), [], Drawn: false);
    }

    // Two readers made the same point: one reader saying it twice says nothing about it.
    private static IEnumerable<string> ReadersOf(string[] pair, FindingSet findings) =>
        pair.SelectMany(id => findings.All.Where(item => item.Id == id)).Select(item => item.Finding.Reader);

    private static Dictionary<string, MapPlace> PlacesOf(FindingSet findings, Dictionary<string, MapDraftPlace?> given, MapStep[] steps) =>
        findings.All.ToDictionary(
            item => item.Id,
            item =>
            {
                MapDraftPlace? place = given.GetValueOrDefault(item.Id);
                return new MapPlace(
                    string.IsNullOrWhiteSpace(place?.Name) ? item.Finding.Claim : place.Name.Trim(),
                    steps.FirstOrDefault(step => step.Id == place?.Step)?.Id ?? steps[0].Id);
            },
            StringComparer.Ordinal);

    private static MapStep? StepOf(MapDraftStep? step) =>
        step is { Id.Length: > 0, Name.Length: > 0 }
            ? new MapStep(step.Id, step.Name, step.Text ?? "", step.Who is "agent" or "agent-open" ? step.Who : "human", step.Link ?? "")
            : null;

    // `I1. Sell the shop. [stated]` as a sentence for a person.
    private static string Plain(string section) => Marks().Replace(string.Join(' ', section.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), "").Trim();

    [GeneratedRegex(@"\*\*|\bI[0-9]{1,2}[.:)] ?| ?\[(?:stated|inferred)\]")]
    private static partial Regex Marks();
}
