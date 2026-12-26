namespace Claustrum.Metaconcert;

/// <summary>What the person asked to have diagnosed: the report, a folder of the repository it is about, and how long one member may take.</summary>
internal sealed record DiagnosisRequest(string Report, string Folder, int TimeoutSeconds);
