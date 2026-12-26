using System.Text.Json;
using System.Text.RegularExpressions;
using Claustrum.Core.Model;
using Claustrum.Metaconcert;
using Claustrum.Tests.Testing;

namespace Claustrum.Tests.Metaconcert.Reasoning;

public sealed partial class MapTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("claustrum-home-").FullName;

    public void Dispose() => TempTree.Delete(home);

    private static FindingSet Findings(string text = "", string proof = "") => new(
        [
            new GroupedFinding("E1", new Finding("E1", "mc-explorer", "A shop stays open.", text, IsCondition: false), FindingGroup.Absent, proof),
            new GroupedFinding("C1", new Finding("C1", "mc-critic", "Parents stay.", "", IsCondition: true), FindingGroup.Touched, ""),
        ],
        ["E1"]);

    private static ReasoningMap MapOf(FindingSet findings, string answer, string[]? silent = null, bool notMine = false) => new(
        MapPlan.Read(answer, findings) ?? throw new InvalidOperationException("no plan"), findings,
        new ReasoningGaps { Silent = silent ?? [] }, MapWords.In("en", notMine), "en", "Claude", notMine);

    // lang=json
    private const string Answer = """
        {"title": "T", "idea": "I", "steps": [{"id": "s1", "name": "N", "text": "X"}, {"id": "s2", "name": "M", "who": "robot"}, {"id": "s2", "name": "again"}, {"name": "no id"}, null],
         "findings": {"E1": {"name": "Shop", "step": "s2"}, "C1": {"name": " ", "step": "s9"}}, "same": [["E1", "C1"], ["E1", "E9"], ["E1"], null],}
        """;

    // A finding the mapper forgot or misplaced is still a finding.
    [Fact]
    public void WhatTheMapperGotWrongIsPutRightAndNothingIsLost()
    {
        MapPlan plan = MapPlan.Read(Answer, Findings()) ?? throw new InvalidOperationException("no plan");

        Assert.Equal([("s1", "human"), ("s2", "human")], plan.Steps.Select(step => (step.Id, step.Who)));
        Assert.Equal(new MapPlace("Shop", "s2"), plan.Places["E1"]);
        Assert.Equal(new MapPlace("Parents stay.", "s1"), plan.Places["C1"]);
        Assert.Equal(["E1", "C1"], Assert.Single(plan.Same));
    }

    [Theory]
    [InlineData("No map today.")]
    [InlineData(/*lang=json,strict*/ "{\"title\": \"T\", \"idea\": \"I\", \"steps\": []}")]
    [InlineData(/*lang=json,strict*/ "{\"title\": \"T\", \"steps\": [{\"id\": \"s1\", \"name\": \"N\"}]}")]
    [InlineData(/*lang=json,strict*/ "{\"title\": \"T\", \"idea\": \"I\", \"steps\": 3}")]
    public void AnAnswerWithNoMapInItIsNotOne(string answer) => Assert.Null(MapPlan.Read(answer, Findings()));

    [Fact]
    public void ThePageHoldsEverythingAndNoQuoteCanBreakOutOfIt()
    {
        FindingSet findings = Findings("(a habit)\nSaid in [U3], claim K2, twice.\n> \"</script><script>alert(1)</script>\" [U3]", "> \"it **is** so\" [A2]");

        string page = MapPage.Write(MapOf(findings, Answer, silent: ["mc-verifier"]), "m");

        Assert.DoesNotContain("__DATA__", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)", page, StringComparison.Ordinal);
        using JsonDocument data = JsonDocument.Parse(Data().Match(page).Groups["json"].Value);
        JsonElement item = data.RootElement.GetProperty("items").GetProperty("E1");
        Assert.Equal("absent", item.GetProperty("group").GetString());
        Assert.Equal("(a habit)\nSaid, twice.\n> \"</script><script>alert(1)</script>\" [U3]", item.GetProperty("text").GetString());
        Assert.Equal("> \"it is so\" [A2]", item.GetProperty("proof").GetString());
        Assert.Equal("One part is missing: nobody checked the facts.", Assert.Single(data.RootElement.GetProperty("notes").EnumerateArray()).GetString());
    }

    // One reader saying a thing twice is not two readers agreeing.
    [Fact]
    public void OnlyTwoReadersCanMakeTheSamePoint()
    {
        GroupedFinding[] all = Findings().All;
        FindingSet findings = new([all[0], all[0] with { Id = "E2" }, all[1]], []);
        string answer = /*lang=json,strict*/ """{"title": "T", "idea": "I", "steps": [{"id": "s1", "name": "N"}], "same": [["E1", "E2"], ["E2", "C1"]]}""";

        Assert.Equal(["E2", "C1"], Assert.Single(MapPlan.Read(answer, findings)?.Same ?? []));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "Claude's proposal, which the author did not answer")]
    public void OnSomebodyElsesTextThePageDoesNotSayYou(bool notMine, string? expected)
    {
        string page = MapPage.Write(MapOf(Findings(), Answer, notMine: notMine), "m");
        using JsonDocument data = JsonDocument.Parse(Data().Match(page).Groups["json"].Value);

        Assert.Equal(expected, data.RootElement.GetProperty("titles").TryGetProperty("open", out JsonElement open) ? open.GetString() : null);
        Assert.Contains("Object.assign(T, D.titles)", page, StringComparison.Ordinal);
    }

    // A splitter that padded its section with spaces kept this busy for seconds.
    [Fact]
    public void AProblemFullOfSpacesIsWrittenAtOnce()
    {
        MapPlan plan = MapPlan.Without("t", $"It{new string(' ', 60_000)}closes. [stated]", "I1. Open.", MapWords.In("en", notMine: false), Findings());

        Assert.Equal(("It closes.", "Open."), (plan.Steps[0].Text, plan.Idea));
    }

    // What the page's script reads, name by name: a renamed property would draw an empty page and fail nothing else.
    [Fact]
    public void ThePagesScriptFindsEveryNameItUses()
    {
        string page = MapPage.Write(MapOf(Findings(), Answer), "m");
        using JsonDocument data = JsonDocument.Parse(Data().Match(page).Groups["json"].Value);

        Assert.All(Used().Matches(page[page.IndexOf("const D =", StringComparison.Ordinal)..]).Select(match => match.Groups["name"].Value).Distinct(), name =>
            Assert.True(data.RootElement.TryGetProperty(name, out _), $"map.html reads D.{name}, which the page's data does not have"));
    }

    // The text the page copies names a row of reasoning.md: a page and a row that disagree would send the person's marks to nobody.
    [Fact]
    public void ThePageAndItsRowCarryTheSameName()
    {
        ReasoningMap map = MapOf(Findings(), Answer);
        DateTime now = new(2026, 12, 26, 9, 5, 0, DateTimeKind.Local);

        string path = MapPage.Save(new HomeRedirectPlatform(home), name => MapPage.Write(map, name), now);
        string row = ReasoningLedger.Row(new ReasoningOutcome(RunStatus.Success, null, map, ["mc-splitter"], Splits: 1), map, isConversation: false, path, now);

        using JsonDocument data = JsonDocument.Parse(Data().Match(File.ReadAllText(path)).Groups["json"].Value);
        Assert.Contains($"| map {data.RootElement.GetProperty("map").GetString()} |", row, StringComparison.Ordinal);
    }

    [Fact]
    public void AMapIsPrivateAndNeverWrittenOverAnother()
    {
        HomeRedirectPlatform platform = new(home);
        DateTime now = new(2026, 12, 26, 9, 5, 0, DateTimeKind.Local);

        string[] saved = [MapPage.Save(platform, name => $"one {name}", now), MapPage.Save(platform, name => $"two {name}", now)];

        Assert.Equal(["2026-12-26-0905.html", "2026-12-26-0905-2.html"], saved.Select(path => Path.GetFileName(path)));
        Assert.Equal(["one 2026-12-26-0905", "two 2026-12-26-0905-2"], saved.Select(File.ReadAllText));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(saved[0]));
    }

    [Fact]
    public void AFolderThatCannotBeWrittenIsAnErrorAndNotAHundredNames()
    {
        File.WriteAllText(Path.Combine(home, ".metaconcert"), "a file in the way");

        Assert.ThrowsAny<IOException>(() => MapPage.Save(new HomeRedirectPlatform(home), _ => "one", DateTime.Now));
    }

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void EveryFixedSentenceIsThereInBothLanguages(string language)
    {
        MapWords words = MapWords.In(language, notMine: false);

        Assert.All(typeof(MapWords).GetProperties().Where(property => property.PropertyType == typeof(string)), property =>
            Assert.False(string.IsNullOrWhiteSpace((string?)property.GetValue(words)), property.Name));
        string[] members = [.. MemberLibrary.Embedded().Members.Values.Where(member => member.Domain == "reasoning" && member.Phase is "read" or "compare").Select(member => member.Name), "other"];
        Assert.Equal(members.Order(), words.Missing.Keys.Order());
        Assert.All(typeof(MapWordsForAuthor).GetProperties(), property => Assert.False(string.IsNullOrWhiteSpace((string?)property.GetValue(words.Author)), property.Name));
        Assert.NotEqual(words.Absent, MapWords.In(language, notMine: true).Absent);
    }

    [Theory]
    [InlineData("it", "the cat", "it")]
    [InlineData("Italiano", "", "it")]
    [InlineData("it-IT", "", "it")]
    [InlineData("French", "il libro che non è qui", "en")]
    [InlineData(null, "Aprire la sera, perché chi lavora non riesce a venire con gli orari di oggi.", "it")]
    [InlineData(null, "Open in the evening, for the people that cannot come.", "en")]
    [InlineData(null, "", "en")]
    public void TheHeadingsFollowTheLanguageAskedForOrTheTexts(string? asked, string written, string expected) =>
        Assert.Equal(expected, MapWords.LanguageOf(asked, written));

    [GeneratedRegex(@"<script type=""application/json"" id=""data"">(?<json>.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex Data();

    [GeneratedRegex(@"\bD\.(?<name>[a-z]+)")]
    private static partial Regex Used();
}
