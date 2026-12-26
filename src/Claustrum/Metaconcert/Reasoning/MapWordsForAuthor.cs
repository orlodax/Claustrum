namespace Claustrum.Metaconcert;

/// <summary>What replaces every "you" on a map whose text was written by somebody other than its reader. The last three are the page's own.</summary>
internal sealed record MapWordsForAuthor(string Left, string Absent, string Touched, string You, string Open, string Taken);
