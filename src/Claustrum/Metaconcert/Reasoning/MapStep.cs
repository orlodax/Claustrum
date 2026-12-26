namespace Claustrum.Metaconcert;

/// <summary>One step of the reasoning. <see cref="Who"/>: <c>human</c>, <c>agent</c> (the person took it up) or <c>agent-open</c> (never answered).</summary>
internal sealed record MapStep(string Id, string Name, string Text, string Who, string Link);
