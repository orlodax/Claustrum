using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

/// <summary>Why a run stopped to ask. The answers each one takes are in <see cref="AnswerRules"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PauseKind>))]
internal enum PauseKind
{
    Start,
    HeldPassage,
    Choose,
    TestFailed,
    Inconclusive,
    Questions,
    MapWrong,
    MapUnclear,
}
