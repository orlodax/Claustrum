using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

/// <summary>The kinds of finding the report has a heading for, in its order; <see cref="Covered"/> are only named at the end.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FindingGroup>))]
internal enum FindingGroup
{
    [JsonStringEnumMemberName("absent")]
    Absent,

    [JsonStringEnumMemberName("agent")]
    Agent,

    [JsonStringEnumMemberName("touched")]
    Touched,

    [JsonStringEnumMemberName("bends")]
    Bends,

    [JsonStringEnumMemberName("facts")]
    Facts,

    [JsonStringEnumMemberName("other")]
    Other,

    [JsonStringEnumMemberName("covered")]
    Covered,
}
