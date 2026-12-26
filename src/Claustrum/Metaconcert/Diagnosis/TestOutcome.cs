using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

[JsonConverter(typeof(JsonStringEnumConverter<TestOutcome>))]
internal enum TestOutcome
{
    Stood,
    Died,
    Inconclusive,
}
