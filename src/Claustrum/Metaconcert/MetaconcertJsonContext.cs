using System.Text.Json;
using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

// AGENTS.md "All JSON goes through a source-generated context". Compact: a receipt is one line of receipts.jsonl. Lenient on the way in, since
// a member wrote it: a trailing comma is no reason to draw no map.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip)]
[JsonSerializable(typeof(MemberReceipt))]
[JsonSerializable(typeof(MapDraft))]
[JsonSerializable(typeof(MapPageData))]
[JsonSerializable(typeof(Dictionary<string, MapWords>))]
[JsonSerializable(typeof(DiagnosisState))]
[JsonSerializable(typeof(DiagnosisRoster))]
[JsonSerializable(typeof(DiagnosisAnswer))]
[JsonSerializable(typeof(MemberResult))]
[JsonSerializable(typeof(MemberProcess))]
internal sealed partial class MetaconcertJsonContext : JsonSerializerContext;
