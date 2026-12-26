namespace Claustrum.Metaconcert;

/// <summary>What <c>metaconcert/map/map.html</c> reads: the names here are the ones its script uses. <c>Map</c> is the name
/// by which <see cref="ReasoningLedger"/> knows the run: the text the page copies says in which row the person's marks go.</summary>
internal sealed record MapPageData(
    string Map,
    string Title,
    string Idea,
    MapStep[] Steps,
    string[][] Same,
    Dictionary<string, MapPageItem> Items,
    string[] First,
    string Agent,
    string Lang,
    string[] Notes,
    Dictionary<string, string> Titles);

internal sealed record MapPageItem(string Name, string Step, FindingGroup Group, string Claim, string Text, string Proof);
