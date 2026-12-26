using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

// What the run does next, or was doing when it stopped to ask. The order of a whole run is this order, with the loops a pause opens.
[JsonConverter(typeof(JsonStringEnumConverter<DiagnosisStep>))]
internal enum DiagnosisStep
{
    Intake,
    Map,
    Hypothesise,
    Test,
    NewTest,
    Criteria,
    Build,
    Commit,
    Attack,
    Ended,
}
